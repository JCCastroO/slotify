using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using OperationResult;
using Slotify.Booking.Application;
using Slotify.Booking.Domain;
using Slotify.Booking.Infrastructure;
using Slotify.Booking.Infrastructure.Persistence;
using Slotify.BuildingBlocks.Messaging;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class BookingOutboxTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset OccurredAt = new(2030, 5, 6, 10, 0, 0, TimeSpan.FromHours(-3));

    private static readonly Guid BookingId = Guid.Parse("0190a1b2-0000-7000-8000-000000000001");

    private static OutboxTestEvent NewEvent() => new OutboxTestEvent(Guid.CreateVersion7(), OccurredAt, BookingId, OutboxTestReason.TooLate);

    private static BookingDbContext NewContext(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<BookingDbContext>();
        builder.UseBookingNpgsql(connectionString);
        return new BookingDbContext(builder.Options);
    }

    private static BookingOutbox NewOutbox(BookingDbContext context)
    {
        var registry = new IntegrationEventRegistry();
        registry.Register<OutboxTestEvent>(OutboxTestEvent.TypeName);
        return new BookingOutbox(context, new OutboxWriter(registry));
    }

    private async Task<string> MigratedAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        return connectionString;
    }

    private static void AddBusinessChange(BookingDbContext context)
    {
        new ReservationRepository(context).Add(Reservation.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            new DateTimeOffset(2030, 5, 6, 10, 0, 0, TimeSpan.Zero),
            new BookedService("Haircut", 45, 5000, "BRL"),
            new DateTimeOffset(2030, 5, 1, 9, 0, 0, TimeSpan.Zero)));
    }

    private static Task<Result<bool>> ExecuteAsync(BookingDbContext context, Func<CancellationToken, Task<Result<bool>>> work) =>
        ((IBookingTransactions)context).ExecuteAsync(work, null, default);

    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    private static async Task<(long Messages, long BusinessRows)> CountAsync(string connectionString) =>
        ((long)(await ScalarAsync(connectionString, "SELECT count(*) FROM booking.outbox_messages"))!,
            (long)(await ScalarAsync(connectionString, "SELECT count(*) FROM booking.bookings"))!);

    [Fact]
    public async Task A_committed_transaction_stores_the_pending_message_with_the_business_change()
    {
        var connectionString = await MigratedAsync();
        await using var context = NewContext(connectionString);
        var message = NewEvent();

        var result = await ExecuteAsync(context, async ct =>
        {
            AddBusinessChange(context);
            NewOutbox(context).Enqueue(message);
            await context.SaveChangesAsync(ct);
            return Result.Success(true);
        });

        Assert.True(result.IsSuccess);
        Assert.Equal((1L, 1L), await CountAsync(connectionString));
        await using var read = NewContext(connectionString);
        var stored = await read.Set<OutboxMessage>().SingleAsync();
        Assert.Equal(message.MessageId, stored.Id);
        Assert.Equal(OutboxTestEvent.TypeName, stored.Type);
        Assert.Equal(OccurredAt, stored.OccurredAt);
        Assert.Equal(OccurredAt, stored.NextAttemptAt);
        Assert.Equal(0, stored.Attempts);
        Assert.Equal(OutboxStatus.Pending, stored.Status);
        Assert.Null(stored.ProcessedAt);
        Assert.Null(stored.LastError);
        var payload = JsonDocument.Parse(stored.Payload).RootElement;
        Assert.Equal(message.MessageId, payload.GetProperty("messageId").GetGuid());
        Assert.Equal(TimeSpan.Zero, payload.GetProperty("occurredAt").GetDateTimeOffset().Offset);
        Assert.Equal(BookingId, payload.GetProperty("bookingId").GetGuid());
        Assert.Equal("TooLate", payload.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task A_failed_result_rolls_back_the_already_saved_message()
    {
        var connectionString = await MigratedAsync();
        await using var context = NewContext(connectionString);

        var result = await ExecuteAsync(context, async ct =>
        {
            AddBusinessChange(context);
            NewOutbox(context).Enqueue(NewEvent());
            Assert.Equal(2, await context.SaveChangesAsync(ct));
            return Result.Error<bool>(new InvalidOperationException("rejected"));
        });

        Assert.False(result.IsSuccess);
        Assert.Equal((0L, 0L), await CountAsync(connectionString));
    }

    [Fact]
    public async Task An_exception_in_the_transaction_leaves_no_message()
    {
        var connectionString = await MigratedAsync();
        await using var context = NewContext(connectionString);

        await Assert.ThrowsAsync<NotSupportedException>(() => ExecuteAsync(context, async ct =>
        {
            AddBusinessChange(context);
            NewOutbox(context).Enqueue(NewEvent());
            await context.SaveChangesAsync(ct);
            throw new NotSupportedException();
        }));

        Assert.Equal((0L, 0L), await CountAsync(connectionString));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_transient_retry_stores_the_message_once(bool savedBeforeTheFailure)
    {
        var connectionString = await MigratedAsync();
        await using var context = NewContext(connectionString);
        var message = NewEvent();
        var attempts = 0;

        var result = await ExecuteAsync(context, async ct =>
        {
            attempts++;
            AddBusinessChange(context);
            NewOutbox(context).Enqueue(message);
            if (savedBeforeTheFailure)
            {
                await context.SaveChangesAsync(ct);
            }

            if (attempts == 1)
            {
                throw new PostgresException("could not serialize access", "ERROR", "ERROR", PostgresErrorCodes.SerializationFailure);
            }

            await context.SaveChangesAsync(ct);
            return Result.Success(true);
        });

        Assert.True(result.IsSuccess);
        Assert.Equal(2, attempts);
        Assert.Equal((1L, 1L), await CountAsync(connectionString));
    }

    [Fact]
    public async Task An_unregistered_event_type_cannot_be_enqueued()
    {
        var connectionString = await MigratedAsync();
        await using var context = NewContext(connectionString);

        Assert.Throws<InvalidOperationException>(
            () => NewOutbox(context).Enqueue(new OtherOutboxTestEvent(Guid.CreateVersion7(), OccurredAt)));
        await context.SaveChangesAsync();

        Assert.Equal((0L, 0L), await CountAsync(connectionString));
    }

    [Fact]
    public async Task The_module_registration_provides_the_outbox_on_the_modules_unit_of_work()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var factory = ApiFactory.Create(Environments.Production, connectionString)
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(
                services => services.AddIntegrationEvent<OutboxTestEvent>(OutboxTestEvent.TypeName)));
        await factory.Services.MigrateBookingModuleAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var outbox = scope.ServiceProvider.GetRequiredService<IBookingOutbox>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IBookingUnitOfWork>();

        outbox.Enqueue(NewEvent());
        Assert.Equal((0L, 0L), await CountAsync(connectionString));
        var saved = await unitOfWork.SaveChangesAsync(default);

        Assert.True(saved.IsSuccess);
        Assert.Equal((1L, 0L), await CountAsync(connectionString));
    }

    [Fact]
    public async Task The_production_registry_starts_without_events()
    {
        await using var factory = ApiFactory.Create(Environments.Production, "Host=localhost;Database=unused;Username=postgres;Password=unused");
        await using var scope = factory.Services.CreateAsyncScope();

        Assert.Throws<InvalidOperationException>(
            () => scope.ServiceProvider.GetRequiredService<IBookingOutbox>().Enqueue(NewEvent()));
    }

    [Fact]
    public async Task The_migration_creates_the_table_its_constraints_and_the_partial_index()
    {
        var connectionString = await MigratedAsync();

        Assert.Equal(1L, await ScalarAsync(connectionString,
            "SELECT count(*) FROM booking.\"__EFMigrationsHistory\" WHERE \"MigrationId\" LIKE '%_AddOutboxMessages'"));
        Assert.Equal(
            "id uuid NO, type character varying(100) NO, payload jsonb NO, occurred_at timestamp with time zone NO, "
            + "attempts integer NO, next_attempt_at timestamp with time zone NO, processed_at timestamp with time zone YES, "
            + "status text NO, last_error character varying(500) YES",
            await ScalarAsync(connectionString,
                """
                SELECT string_agg(
                    concat_ws(' ', column_name, data_type || coalesce('(' || character_maximum_length || ')', ''), is_nullable),
                    ', ' ORDER BY ordinal_position)
                FROM information_schema.columns
                WHERE table_schema = 'booking' AND table_name = 'outbox_messages'
                """));
        Assert.Equal("ck_outbox_messages_status, pk_outbox_messages", await ScalarAsync(connectionString,
            "SELECT string_agg(conname, ', ' ORDER BY conname) FROM pg_constraint WHERE conrelid = 'booking.outbox_messages'::regclass"));
        Assert.Equal(
            "CREATE INDEX ix_outbox_messages_due ON booking.outbox_messages USING btree (next_attempt_at) WHERE (status = 'pending'::text)",
            await ScalarAsync(connectionString,
                "SELECT indexdef FROM pg_indexes WHERE schemaname = 'booking' AND indexname = 'ix_outbox_messages_due'"));
        await using var context = NewContext(connectionString);
        Assert.False(context.Database.HasPendingModelChanges());
    }

    [Fact]
    public async Task A_recorded_error_stores_no_exception_message()
    {
        var connectionString = await MigratedAsync();
        await using var context = NewContext(connectionString);
        var message = OutboxMessage.Pending(Guid.CreateVersion7(), OutboxTestEvent.TypeName, "{}", OccurredAt);
        message.RecordError(new DbUpdateException(
            "ana@example.com",
            new PostgresException("ana@example.com", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation)));

        context.Set<OutboxMessage>().Add(message);
        await context.SaveChangesAsync();

        Assert.Equal(
            "Microsoft.EntityFrameworkCore.DbUpdateException (SqlState 23505)",
            await ScalarAsync(connectionString, "SELECT last_error FROM booking.outbox_messages"));
    }

    [Theory]
    [InlineData("pending", true)]
    [InlineData("processed", true)]
    [InlineData("dead", true)]
    [InlineData("failed", false)]
    public async Task The_status_check_allows_only_the_three_statuses(string status, bool allowed)
    {
        var connectionString = await MigratedAsync();
        var insert = () => ScalarAsync(connectionString,
            $"""
            INSERT INTO booking.outbox_messages (id, type, payload, occurred_at, attempts, next_attempt_at, status)
            VALUES (gen_random_uuid(), 't', '{"{}"}', now(), 0, now(), '{status}')
            """);

        if (allowed)
        {
            await insert();
            return;
        }

        var exception = await Assert.ThrowsAsync<PostgresException>(insert);
        Assert.Equal("ck_outbox_messages_status", exception.ConstraintName);
    }
}
