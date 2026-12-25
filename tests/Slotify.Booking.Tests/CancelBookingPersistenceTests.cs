using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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
public class CancelBookingPersistenceTests(PostgresFixture postgres)
{
    private static readonly Guid BusinessId = Guid.NewGuid();
    private static readonly Guid ServiceId = Guid.NewGuid();
    private static readonly Guid OwnerId = Guid.NewGuid();
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2030, 5, 1, 12, 0, 0, TimeSpan.Zero);
    private const string TenAm = "2030-05-06T10:00:00Z";

    private async Task<string> MigratedAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        return connectionString;
    }

    private static BookingDbContext NewContext(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<BookingDbContext>();
        builder.UseBookingNpgsql(connectionString);
        return new BookingDbContext(builder.Options);
    }

    private static BookingMetrics NewMetrics() =>
        new(new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>());

    private static async Task<Guid> BookAsync(string connectionString, Guid clientId, string startsAt)
    {
        var data = new SchedulingData(
            "UTC",
            new ServiceSnapshot(ServiceId, "Haircut", 60, 5000, "BRL", true),
            [new ProfessionalSchedule(Ana, [new CatalogWorkingInterval(DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(17, 0))], [])]);
        await using var context = NewContext(connectionString);
        var handler = new CreateBookingHandler(
            new FakeContract(data),
            new ReservationRepository(context),
            context,
            new IdempotencyKeys(context),
            context,
            new FixedClock(Now),
            NewMetrics(),
            NullLogger<CreateBookingHandler>.Instance);
        var result = await handler.Handle(new CreateBooking(BusinessId, clientId, ServiceId, Ana, startsAt, "key-" + Guid.NewGuid()), default);
        Assert.True(result.TryGetValue(out var created), result.Exception?.Message);
        return created.Id;
    }

    private static async Task<Result> CancelAsync(string connectionString, Guid bookingId, Guid userId)
    {
        await using var context = NewContext(connectionString);
        var handler = new CancelBookingHandler(
            new ReservationRepository(context),
            new FakeOwnership(),
            context,
            context,
            new FixedClock(Now),
            NewMetrics(),
            NullLogger<CancelBookingHandler>.Instance);
        return await handler.Handle(new CancelBooking(bookingId, userId), default);
    }

    [Fact]
    public async Task Cancel_frees_the_slot_immediately_so_a_new_booking_in_it_succeeds()
    {
        var connectionString = await MigratedAsync();
        var client = Guid.NewGuid();
        var id = await BookAsync(connectionString, client, TenAm);

        var cancelled = await CancelAsync(connectionString, id, client);
        var rebooked = await BookAsync(connectionString, Guid.NewGuid(), TenAm);

        Assert.True(cancelled.IsSuccess);
        Assert.NotEqual(id, rebooked);
        Assert.Equal("cancelled", await Scalar<string>(connectionString, $"SELECT status FROM booking.bookings WHERE id = '{id}'"));
        Assert.Equal(client, await Scalar<Guid>(connectionString, $"SELECT cancelled_by FROM booking.bookings WHERE id = '{id}'"));
        Assert.Equal(2, await Scalar<int>(connectionString, $"SELECT version FROM booking.bookings WHERE id = '{id}'"));
    }

    [Fact]
    public async Task Another_client_gets_not_found_and_the_booking_stays_confirmed()
    {
        var connectionString = await MigratedAsync();
        var id = await BookAsync(connectionString, Guid.NewGuid(), TenAm);

        var result = await CancelAsync(connectionString, id, Guid.NewGuid());

        Assert.Equal("booking.not_found.booking", Assert.IsType<BookingException>(result.Exception).Code);
        Assert.Equal("confirmed", await Scalar<string>(connectionString, $"SELECT status FROM booking.bookings WHERE id = '{id}'"));
    }

    [Fact]
    public async Task A_repeated_cancel_succeeds_and_changes_nothing()
    {
        var connectionString = await MigratedAsync();
        var client = Guid.NewGuid();
        var id = await BookAsync(connectionString, client, TenAm);
        Assert.True((await CancelAsync(connectionString, id, client)).IsSuccess);

        var again = await CancelAsync(connectionString, id, OwnerId);

        Assert.True(again.IsSuccess);
        Assert.Equal(2, await Scalar<int>(connectionString, $"SELECT version FROM booking.bookings WHERE id = '{id}'"));
        Assert.Equal(client, await Scalar<Guid>(connectionString, $"SELECT cancelled_by FROM booking.bookings WHERE id = '{id}'"));
    }

    [Fact]
    public async Task A_cancel_waits_for_a_concurrent_change_holding_the_row_lock_and_applies_to_fresh_data()
    {
        var connectionString = await MigratedAsync();
        var client = Guid.NewGuid();
        var id = await BookAsync(connectionString, client, TenAm);
        var newStart = new DateTimeOffset(2030, 5, 6, 14, 0, 0, TimeSpan.Zero);

        await using var other = NewContext(connectionString);
        var locked = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        IBookingTransactions transactions = other;
        var holder = transactions.ExecuteAsync(
            async ct =>
            {
                var held = await new ReservationRepository(other).GetForUpdateAsync(id, ct);
                Assert.True(held!.Reschedule(BookingActor.Client, newStart, null, Now).IsSuccess);
                await other.SaveChangesAsync(ct);
                locked.SetResult();
                await release.Task;
                return Result.Success(true);
            },
            null,
            default);
        await locked.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var cancel = CancelAsync(connectionString, id, client);
        await Task.Delay(TimeSpan.FromSeconds(1));
        Assert.False(cancel.IsCompleted);
        release.SetResult();
        Assert.True((await holder).IsSuccess);
        var result = await cancel.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(result.IsSuccess);
        Assert.Equal("cancelled", await Scalar<string>(connectionString, $"SELECT status FROM booking.bookings WHERE id = '{id}'"));
        Assert.Equal(3, await Scalar<int>(connectionString, $"SELECT version FROM booking.bookings WHERE id = '{id}'"));
        Assert.Equal(newStart.UtcDateTime, await Scalar<DateTime>(connectionString, $"SELECT starts_at FROM booking.bookings WHERE id = '{id}'"));
    }

    [Fact]
    public async Task Concurrent_cancels_of_one_booking_both_succeed_and_exactly_one_writes()
    {
        var connectionString = await MigratedAsync();
        var client = Guid.NewGuid();
        var id = await BookAsync(connectionString, client, TenAm);

        var results = await Task.WhenAll(
            CancelAsync(connectionString, id, client),
            CancelAsync(connectionString, id, OwnerId),
            CancelAsync(connectionString, id, client),
            CancelAsync(connectionString, id, OwnerId));

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Equal(2, await Scalar<int>(connectionString, $"SELECT version FROM booking.bookings WHERE id = '{id}'"));
        Assert.Equal("cancelled", await Scalar<string>(connectionString, $"SELECT status FROM booking.bookings WHERE id = '{id}'"));
    }

    private static async Task<T> Scalar<T>(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        var value = (await command.ExecuteScalarAsync())!;
        return typeof(T) == typeof(DateTime) ? (T)(object)((DateTime)value).ToUniversalTime() : (T)value;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeOwnership : IBusinessOwnership
    {
        public Task<bool> IsOwnerOfAsync(Guid businessId, Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(businessId == BusinessId && userId == OwnerId);
    }

    private sealed class FakeContract(SchedulingData data) : ISchedulingReadContract
    {
        public Task<SchedulingReadResult> GetSchedulingDataAsync(SchedulingQuery query, CancellationToken cancellationToken) =>
            Task.FromResult(SchedulingReadResult.Found(data));
    }
}
