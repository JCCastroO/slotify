using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using OperationResult;
using Slotify.Payments.Application;
using Slotify.Payments.Infrastructure;
using Slotify.Payments.Infrastructure.Persistence;
using Slotify.BuildingBlocks.Messaging;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;

namespace Slotify.Payments.Tests;

[Collection(PostgresCollection.Name)]
public class PaymentsOutboxTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset OccurredAt = new(2030, 5, 6, 10, 0, 0, TimeSpan.FromHours(-3));

    private static readonly Guid BookingId = Guid.Parse("0190a1b2-0000-7000-8000-000000000001");

    private static PaymentsTestEvent NewEvent() => new PaymentsTestEvent(Guid.CreateVersion7(), OccurredAt, BookingId);

    private static PaymentsDbContext NewContext(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<PaymentsDbContext>();
        builder.UsePaymentsNpgsql(connectionString);
        return new PaymentsDbContext(builder.Options);
    }

    private static PaymentsOutbox NewOutbox(PaymentsDbContext context)
    {
        var registry = new IntegrationEventRegistry();
        registry.Register<PaymentsTestEvent>(PaymentsTestEvent.TypeName);
        return new PaymentsOutbox(context, new OutboxWriter(registry));
    }

    private async Task<string> MigratedAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        return connectionString;
    }

    private static void AddBusinessChange(PaymentsDbContext context)
    {
        context.WebhookEventRecords.Add(new WebhookEventRecord
        {
            EventId = Guid.NewGuid().ToString("N"),
            Txid = "txid",
            ReceivedAt = DateTimeOffset.UnixEpoch,
        });
    }

    private static Task<Result<bool>> ExecuteAsync(PaymentsDbContext context, Func<CancellationToken, Task<Result<bool>>> work) =>
        ((IPaymentsTransactions)context).ExecuteAsync(work, null, default);

    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    private static async Task<(long Messages, long BusinessRows)> CountAsync(string connectionString) =>
        ((long)(await ScalarAsync(connectionString, "SELECT count(*) FROM payments.outbox_messages"))!,
            (long)(await ScalarAsync(connectionString, "SELECT count(*) FROM payments.webhook_events"))!);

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
        Assert.Equal(PaymentsTestEvent.TypeName, stored.Type);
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
            () => NewOutbox(context).Enqueue(new OtherPaymentsTestEvent(Guid.CreateVersion7(), OccurredAt)));
        await context.SaveChangesAsync();

        Assert.Equal((0L, 0L), await CountAsync(connectionString));
    }

    [Fact]
    public async Task The_module_registration_provides_the_outbox_on_the_modules_unit_of_work()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var factory = ApiFactory.Create(Environments.Production, connectionString)
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(
                services => services.AddIntegrationEvent<PaymentsTestEvent>(PaymentsTestEvent.TypeName)));
        await factory.Services.MigratePaymentsModuleAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var outbox = scope.ServiceProvider.GetRequiredService<IPaymentsOutbox>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IPaymentsUnitOfWork>();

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
            () => scope.ServiceProvider.GetRequiredService<IPaymentsOutbox>().Enqueue(NewEvent()));
    }

    [Fact]
    public async Task The_migration_creates_the_table_its_constraints_and_the_partial_index()
    {
        var connectionString = await MigratedAsync();

        Assert.Equal(1L, await ScalarAsync(connectionString,
            "SELECT count(*) FROM payments.\"__EFMigrationsHistory\" WHERE \"MigrationId\" LIKE '%_AddOutboxMessages'"));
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
                WHERE table_schema = 'payments' AND table_name = 'outbox_messages'
                """));
        Assert.Equal("ck_outbox_messages_status, pk_outbox_messages", await ScalarAsync(connectionString,
            "SELECT string_agg(conname, ', ' ORDER BY conname) FROM pg_constraint WHERE conrelid = 'payments.outbox_messages'::regclass"));
        Assert.Equal(
            "CREATE INDEX ix_outbox_messages_due ON payments.outbox_messages USING btree (next_attempt_at) WHERE (status = 'pending'::text)",
            await ScalarAsync(connectionString,
                "SELECT indexdef FROM pg_indexes WHERE schemaname = 'payments' AND indexname = 'ix_outbox_messages_due'"));
        await using var context = NewContext(connectionString);
        Assert.False(context.Database.HasPendingModelChanges());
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
            INSERT INTO payments.outbox_messages (id, type, payload, occurred_at, attempts, next_attempt_at, status)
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
