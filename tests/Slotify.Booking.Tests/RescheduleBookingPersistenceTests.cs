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
public class RescheduleBookingPersistenceTests(PostgresFixture postgres)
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

    private static readonly SchedulingData Data = new(
        "UTC",
        new ServiceSnapshot(ServiceId, "Haircut", 60, 0, "BRL", true),
        [new ProfessionalSchedule(Ana, [new CatalogWorkingInterval(DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(17, 0))], [])]);

    private static async Task<Guid> BookAsync(string connectionString, Guid clientId, string startsAt)
    {
        await using var context = NewContext(connectionString);
        var handler = new CreateBookingHandler(
            new FakeContract(),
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

    private static async Task<Result<BookingDetails>> RescheduleAsync(
        string connectionString,
        Guid bookingId,
        Guid userId,
        string startsAt,
        bool skipFastPath = false)
    {
        await using var context = NewContext(connectionString);
        IReservationRepository repository = new ReservationRepository(context);
        if (skipFastPath)
        {
            repository = new NoFastPathRepository(repository);
        }

        var handler = new RescheduleBookingHandler(
            new FakeContract(),
            repository,
            new FakeOwnership(),
            context,
            context,
            new FixedClock(Now),
            NewMetrics(),
            NullLogger<RescheduleBookingHandler>.Instance);
        return await handler.Handle(new RescheduleBooking(bookingId, userId, startsAt, null), default);
    }

    [Fact]
    public async Task A_move_of_15_minutes_inside_its_own_slot_updates_the_same_row()
    {
        var connectionString = await MigratedAsync();
        var client = Guid.NewGuid();
        var id = await BookAsync(connectionString, client, TenAm);

        var result = await RescheduleAsync(connectionString, id, client, "2030-05-06T10:15:00Z");

        Assert.True(result.TryGetValue(out var details), result.Exception?.Message);
        Assert.Equal(id, details.Id);
        Assert.Equal(1, await Scalar<long>(connectionString, "SELECT count(*) FROM booking.bookings"));
        Assert.Equal(new DateTime(2030, 5, 6, 10, 15, 0, DateTimeKind.Utc), await Scalar<DateTime>(connectionString, $"SELECT starts_at FROM booking.bookings WHERE id = '{id}'"));
        Assert.Equal(new DateTime(2030, 5, 6, 11, 15, 0, DateTimeKind.Utc), await Scalar<DateTime>(connectionString, $"SELECT ends_at FROM booking.bookings WHERE id = '{id}'"));
        Assert.Equal(2, await Scalar<int>(connectionString, $"SELECT version FROM booking.bookings WHERE id = '{id}'"));
    }

    [Fact]
    public async Task A_taken_target_is_slot_taken_and_the_original_row_is_unchanged()
    {
        var connectionString = await MigratedAsync();
        var client = Guid.NewGuid();
        var id = await BookAsync(connectionString, client, TenAm);
        await BookAsync(connectionString, Guid.NewGuid(), "2030-05-06T14:00:00Z");

        var result = await RescheduleAsync(connectionString, id, client, "2030-05-06T14:00:00Z");

        Assert.Equal("booking.conflict.slot_taken", Assert.IsType<BookingException>(result.Exception).Code);
        await AssertUnchangedAsync(connectionString, id);
    }

    [Fact]
    public async Task The_constraint_alone_rejects_a_taken_target_when_the_fast_path_is_skipped()
    {
        var connectionString = await MigratedAsync();
        var client = Guid.NewGuid();
        var id = await BookAsync(connectionString, client, TenAm);
        await BookAsync(connectionString, Guid.NewGuid(), "2030-05-06T14:30:00Z");

        var result = await RescheduleAsync(connectionString, id, client, "2030-05-06T14:00:00Z", skipFastPath: true);

        Assert.Equal("booking.conflict.slot_taken", Assert.IsType<BookingException>(result.Exception).Code);
        await AssertUnchangedAsync(connectionString, id);
    }

    [Fact]
    public async Task A_bad_target_is_slot_not_offered_and_the_original_row_is_unchanged()
    {
        var connectionString = await MigratedAsync();
        var client = Guid.NewGuid();
        var id = await BookAsync(connectionString, client, TenAm);

        var result = await RescheduleAsync(connectionString, id, client, "2030-05-06T20:00:00Z");

        Assert.Equal("booking.business.slot_not_offered", Assert.IsType<BookingException>(result.Exception).Code);
        await AssertUnchangedAsync(connectionString, id);
    }

    [Fact]
    public async Task The_same_target_returns_the_booking_and_leaves_the_version_unchanged()
    {
        var connectionString = await MigratedAsync();
        var client = Guid.NewGuid();
        var id = await BookAsync(connectionString, client, TenAm);

        var result = await RescheduleAsync(connectionString, id, client, TenAm);

        Assert.True(result.TryGetValue(out var details), result.Exception?.Message);
        Assert.Equal(id, details.Id);
        await AssertUnchangedAsync(connectionString, id);
    }

    [Fact]
    public async Task Another_client_gets_not_found_and_the_row_is_unchanged()
    {
        var connectionString = await MigratedAsync();
        var id = await BookAsync(connectionString, Guid.NewGuid(), TenAm);

        var result = await RescheduleAsync(connectionString, id, Guid.NewGuid(), "2030-05-06T14:00:00Z");

        Assert.Equal("booking.not_found.booking", Assert.IsType<BookingException>(result.Exception).Code);
        await AssertUnchangedAsync(connectionString, id);
    }

    [Fact]
    public async Task Two_reschedules_racing_for_one_free_slot_have_exactly_one_winner()
    {
        var connectionString = await MigratedAsync();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var firstId = await BookAsync(connectionString, first, TenAm);
        var secondId = await BookAsync(connectionString, second, "2030-05-06T12:00:00Z");

        var results = await Task.WhenAll(
            RescheduleAsync(connectionString, firstId, first, "2030-05-06T15:00:00Z", skipFastPath: true),
            RescheduleAsync(connectionString, secondId, second, "2030-05-06T15:00:00Z", skipFastPath: true));

        Assert.Equal(1, results.Count(result => result.IsSuccess));
        var loser = Assert.Single(results, result => !result.IsSuccess);
        Assert.Equal("booking.conflict.slot_taken", Assert.IsType<BookingException>(loser.Exception).Code);
        Assert.Equal(1, await Scalar<long>(connectionString, "SELECT count(*) FROM booking.bookings WHERE starts_at = '2030-05-06T15:00:00Z'"));
    }

    private static async Task AssertUnchangedAsync(string connectionString, Guid id)
    {
        Assert.Equal(new DateTime(2030, 5, 6, 10, 0, 0, DateTimeKind.Utc), await Scalar<DateTime>(connectionString, $"SELECT starts_at FROM booking.bookings WHERE id = '{id}'"));
        Assert.Equal(1, await Scalar<int>(connectionString, $"SELECT version FROM booking.bookings WHERE id = '{id}'"));
        Assert.Equal("confirmed", await Scalar<string>(connectionString, $"SELECT status FROM booking.bookings WHERE id = '{id}'"));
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

    private sealed class FakeContract : ISchedulingReadContract
    {
        public Task<SchedulingReadResult> GetSchedulingDataAsync(SchedulingQuery query, CancellationToken cancellationToken) =>
            Task.FromResult(SchedulingReadResult.Found(Data));
    }

    private sealed class NoFastPathRepository(IReservationRepository inner) : IReservationRepository
    {
        public void Add(Reservation reservation) => inner.Add(reservation);

        public Task<Reservation?> GetByIdAsync(Guid id, CancellationToken cancellationToken) => inner.GetByIdAsync(id, cancellationToken);

        public Task<Reservation?> GetForUpdateAsync(Guid id, CancellationToken cancellationToken) => inner.GetForUpdateAsync(id, cancellationToken);

        public Task<bool> HasActiveOverlapAsync(Guid professionalId, DateTimeOffset start, DateTimeOffset end, Guid? excludingBookingId, CancellationToken cancellationToken) =>
            Task.FromResult(false);

        public Task<IReadOnlyList<Reservation>> ListByClientAsync(Guid clientId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            inner.ListByClientAsync(clientId, from, to, cancellationToken);

        public Task<IReadOnlyList<Reservation>> ListByBusinessAsync(Guid businessId, Guid? professionalId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            inner.ListByBusinessAsync(businessId, professionalId, from, to, cancellationToken);

        public Task<int> ExpireOverduePendingAsync(Guid professionalId, DateTimeOffset start, DateTimeOffset end, Guid? excludingBookingId, DateTimeOffset now, CancellationToken cancellationToken) =>
            inner.ExpireOverduePendingAsync(professionalId, start, end, excludingBookingId, now, cancellationToken);

        public Task<int> ExpireAllOverduePendingAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
            inner.ExpireAllOverduePendingAsync(now, cancellationToken);

        public Task LockProfessionalAsync(Guid professionalId, CancellationToken cancellationToken) => inner.LockProfessionalAsync(professionalId, cancellationToken);

        public Task<IReadOnlyList<BusyPeriod>> ListBusyPeriodsAsync(IReadOnlyCollection<Guid> professionalIds, DateTimeOffset from, DateTimeOffset to, DateTimeOffset now, CancellationToken cancellationToken) =>
            inner.ListBusyPeriodsAsync(professionalIds, from, to, now, cancellationToken);
    }
}
