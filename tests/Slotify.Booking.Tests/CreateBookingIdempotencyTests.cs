using System.Data.Common;
using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using OperationResult;
using Slotify.Booking.Application;
using Slotify.Booking.Domain;
using Slotify.Booking.Infrastructure.Persistence;
using Slotify.Catalog.Contracts;
using CatalogWorkingInterval = Slotify.Catalog.Contracts.WorkingInterval;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class CreateBookingIdempotencyTests(PostgresFixture postgres)
{
    private const string Monday10 = "2030-05-06T10:00:00Z";

    private static readonly Guid BusinessId = Guid.NewGuid();
    private static readonly Guid ServiceId = Guid.NewGuid();
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2030, 5, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly SchedulingData Data = new(
        "UTC",
        new ServiceSnapshot(ServiceId, "Haircut", 60, 5000, "BRL", true),
        [new ProfessionalSchedule(Ana, [new CatalogWorkingInterval(DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(17, 0))], [])]);

    private sealed class CommitFault
    {
        public bool FailAfterNextCommit { get; set; }
    }

    private sealed class CommitUnknownInterceptor(CommitFault fault) : DbTransactionInterceptor
    {
        public override Task TransactionCommittedAsync(
            DbTransaction transaction,
            TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (fault.FailAfterNextCommit)
            {
                fault.FailAfterNextCommit = false;
                throw new PostgresException("could not serialize access", "ERROR", "ERROR", PostgresErrorCodes.SerializationFailure);
            }

            return base.TransactionCommittedAsync(transaction, eventData, cancellationToken);
        }
    }

    private async Task<string> MigratedAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        return connectionString;
    }

    private static BookingDbContext NewContext(string connectionString, CommitFault? fault = null)
    {
        var builder = new DbContextOptionsBuilder<BookingDbContext>();
        builder.UseBookingNpgsql(connectionString);
        if (fault is not null)
        {
            builder.AddInterceptors(new CommitUnknownInterceptor(fault));
        }

        return new BookingDbContext(builder.Options);
    }

    private static async Task<Result<CreatedBooking>> Book(
        string connectionString,
        Guid clientId,
        string? key,
        string startsAt = Monday10,
        CommitFault? fault = null,
        IMeterFactory? meterFactory = null)
    {
        await using var context = NewContext(connectionString, fault);
        var metrics = new BookingMetrics(meterFactory ?? new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>());
        var handler = new CreateBookingHandler(
            new FakeContract(),
            new ReservationRepository(context),
            context,
            new IdempotencyKeys(context),
            context,
            new FixedClock(),
            metrics,
            NullLogger<CreateBookingHandler>.Instance);
        return await handler.Handle(new CreateBooking(BusinessId, clientId, ServiceId, Ana, startsAt, key), default);
    }

    private static async Task<long> Count(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static CreatedBooking Value(Result<CreatedBooking> result)
    {
        Assert.True(result.TryGetValue(out var value));
        return value;
    }

    private static string Code(Result<CreatedBooking> result) =>
        Assert.IsType<BookingException>(result.Exception).Code;

    [Fact]
    public async Task Twenty_concurrent_identical_requests_all_succeed_with_the_same_booking_and_one_row_each()
    {
        var connectionString = await MigratedAsync();
        var client = Guid.NewGuid();

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => Book(connectionString, client, "key-1"))));

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Single(results.Select(Value).Select(booking => booking.Id).Distinct());
        Assert.Equal(1L, await Count(connectionString, "SELECT count(*) FROM booking.bookings"));
        Assert.Equal(1L, await Count(connectionString, "SELECT count(*) FROM booking.idempotency_keys"));
        Assert.Equal(0L, await Count(connectionString, "SELECT count(*) FROM booking.idempotency_keys WHERE response_body IS NULL"));
    }

    [Fact]
    public async Task A_repeat_returns_the_saved_response_and_counts_an_idempotent_replay()
    {
        var connectionString = await MigratedAsync();
        var client = Guid.NewGuid();
        var meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
        var counter = new MetricCollector<long>(meterFactory, BookingMetrics.MeterName, BookingMetrics.BookingsCreatedName);

        var first = await Book(connectionString, client, "key-1", meterFactory: meterFactory);
        var second = await Book(connectionString, client, "key-1", meterFactory: meterFactory);

        Assert.Equal(Value(first), Value(second));
        Assert.Equal("pending", Value(second).Status);
        Assert.NotNull(Value(second).ExpiresAt);
        Assert.Equal(Value(first).ExpiresAt, Value(second).ExpiresAt);
        Assert.All(counter.GetMeasurementSnapshot(), measurement => Assert.Equal("pending", measurement.Tags["status"]?.ToString()));
        Assert.Equal(
            ["success", "idempotent_replay"],
            counter.GetMeasurementSnapshot().Select(measurement => measurement.Tags["outcome"]?.ToString()));
    }

    [Fact]
    public async Task The_same_key_with_a_different_body_is_a_reuse_conflict_and_creates_nothing_more()
    {
        var connectionString = await MigratedAsync();
        var client = Guid.NewGuid();
        Assert.True((await Book(connectionString, client, "key-1")).IsSuccess);

        var reused = await Book(connectionString, client, "key-1", "2030-05-06T14:00:00Z");

        Assert.Equal("booking.conflict.idempotency_key_reused", Code(reused));
        Assert.Equal(1L, await Count(connectionString, "SELECT count(*) FROM booking.bookings"));
    }

    [Fact]
    public async Task A_slot_taken_failure_leaves_no_key_so_a_retry_with_the_same_key_works()
    {
        var connectionString = await MigratedAsync();
        Assert.True((await Book(connectionString, Guid.NewGuid(), "other")).IsSuccess);
        var client = Guid.NewGuid();

        var failed = await Book(connectionString, client, "key-1");

        Assert.Equal("booking.conflict.slot_taken", Code(failed));
        Assert.Equal(0L, await Count(connectionString, $"SELECT count(*) FROM booking.idempotency_keys WHERE client_id = '{client}'"));

        var free = await Book(connectionString, client, "key-1", "2030-05-06T14:00:00Z");
        Assert.True(free.IsSuccess);
        Assert.Equal(1L, await Count(connectionString, $"SELECT count(*) FROM booking.idempotency_keys WHERE client_id = '{client}'"));
    }

    [Fact]
    public async Task A_commit_unknown_failure_returns_the_same_booking_with_one_row()
    {
        var connectionString = await MigratedAsync();
        var client = Guid.NewGuid();

        var result = await Book(connectionString, client, "key-1", fault: new CommitFault { FailAfterNextCommit = true });

        Assert.True(result.IsSuccess);
        Assert.Equal(1L, await Count(connectionString, "SELECT count(*) FROM booking.bookings"));
        Assert.Equal(1L, await Count(connectionString, $"SELECT count(*) FROM booking.bookings WHERE id = '{Value(result).Id}'"));
        Assert.Equal(1L, await Count(connectionString, "SELECT count(*) FROM booking.idempotency_keys"));
    }

    [Fact]
    public async Task Without_a_key_nothing_is_written()
    {
        var connectionString = await MigratedAsync();

        var result = await Book(connectionString, Guid.NewGuid(), null);

        Assert.Equal("booking.validation.idempotency_key_required", Assert.IsType<BookingException>(result.Exception).Code);
        Assert.Equal(0L, await Count(connectionString, "SELECT count(*) FROM booking.bookings"));
        Assert.Equal(0L, await Count(connectionString, "SELECT count(*) FROM booking.idempotency_keys"));
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeContract : ISchedulingReadContract
    {
        public Task<SchedulingReadResult> GetSchedulingDataAsync(SchedulingQuery query, CancellationToken cancellationToken) =>
            Task.FromResult(SchedulingReadResult.Found(Data));
    }
}
