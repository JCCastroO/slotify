using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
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
public class InlineExpiryTests(PostgresFixture postgres)
{
    private static readonly Guid BusinessId = Guid.NewGuid();
    private static readonly Guid ServiceId = Guid.NewGuid();
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly DateTimeOffset Start = new(2030, 5, 1, 12, 0, 0, TimeSpan.Zero);
    private const string TenAm = "2030-05-06T10:00:00Z";

    private static readonly SchedulingData Data = new(
        "UTC",
        new ServiceSnapshot(ServiceId, "Haircut", 60, 5000, "BRL", true),
        [new ProfessionalSchedule(Ana, [new CatalogWorkingInterval(DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(17, 0))], [])]);

    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
    private readonly MutableClock clock = new(Start);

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

    private MetricCollector<long> CollectExpired() =>
        new(meterFactory, BookingMetrics.MeterName, BookingMetrics.BookingsExpiredName);

    private async Task<Result<CreatedBooking>> BookAsync(string connectionString, string startsAt)
    {
        await using var context = NewContext(connectionString);
        var handler = new CreateBookingHandler(
            new FakeContract(),
            new ReservationRepository(context),
            context,
            new IdempotencyKeys(context),
            context,
            clock,
            new BookingMetrics(meterFactory),
            NullLogger<CreateBookingHandler>.Instance);
        return await handler.Handle(new CreateBooking(BusinessId, Guid.NewGuid(), ServiceId, Ana, startsAt, "key-" + Guid.NewGuid()), default);
    }

    private async Task<CreatedBooking> Created(Task<Result<CreatedBooking>> booking)
    {
        var result = await booking;
        Assert.True(result.TryGetValue(out var created), result.Exception?.Message);
        return created;
    }

    private async Task<Result<AvailableSlots>> SearchAsync(string connectionString)
    {
        await using var context = NewContext(connectionString);
        var handler = new GetAvailableSlotsHandler(
            new FakeContract(),
            new ReservationRepository(context),
            clock,
            new BookingMetrics(meterFactory),
            NullLogger<GetAvailableSlotsHandler>.Instance);
        return await handler.Handle(new GetAvailableSlots(BusinessId, ServiceId, Ana, "2030-05-06"), default);
    }

    private async Task<Result<BookingDetails>> RescheduleAsync(string connectionString, Guid bookingId, Guid clientId, string startsAt)
    {
        await using var context = NewContext(connectionString);
        var handler = new RescheduleBookingHandler(
            new FakeContract(),
            new ReservationRepository(context),
            new NoOwnership(),
            context,
            context,
            clock,
            new BookingMetrics(meterFactory),
            NullLogger<RescheduleBookingHandler>.Instance);
        return await handler.Handle(new RescheduleBooking(bookingId, clientId, startsAt, null), default);
    }

    [Fact]
    public async Task After_15_minutes_another_client_books_the_slot_without_the_job_running()
    {
        var connectionString = await MigratedAsync();
        var collector = CollectExpired();
        var first = await BookAsync(connectionString, TenAm);
        Assert.True(first.TryGetValue(out var pending), first.Exception?.Message);
        Assert.Equal("pending", pending.Status);
        var tooEarly = await BookAsync(connectionString, TenAm);
        Assert.Equal("booking.conflict.slot_taken", Assert.IsType<BookingException>(tooEarly.Exception).Code);
        Assert.Empty(collector.GetMeasurementSnapshot());

        clock.Now = Start + Reservation.PaymentWindow;
        var second = await BookAsync(connectionString, TenAm);

        Assert.True(second.IsSuccess, second.Exception?.Message);
        Assert.Equal("expired", await Scalar<string>(connectionString, $"SELECT status FROM booking.bookings WHERE id = '{pending.Id}'"));
        Assert.Equal(2, await Scalar<int>(connectionString, $"SELECT version FROM booking.bookings WHERE id = '{pending.Id}'"));
        var measurement = Assert.Single(collector.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        Assert.Equal(BookingMetrics.InlineExpirySource, measurement.Tags[BookingMetrics.SourceTag]);
    }

    [Fact]
    public async Task The_slots_endpoint_lists_an_overdue_pending_slot_as_free_but_not_a_live_one()
    {
        var connectionString = await MigratedAsync();
        Assert.True((await BookAsync(connectionString, TenAm)).IsSuccess);
        var tenAm = DateTimeOffset.Parse(TenAm);

        var live = await SearchAsync(connectionString);
        Assert.True(live.TryGetValue(out var before));
        Assert.DoesNotContain(before.Slots, slot => slot.StartsAt == tenAm);

        clock.Now = Start + Reservation.PaymentWindow;
        var overdue = await SearchAsync(connectionString);

        Assert.True(overdue.TryGetValue(out var after));
        Assert.Contains(after.Slots, slot => slot.StartsAt == tenAm && slot.ProfessionalId == Ana);
        Assert.Equal("pending", await Scalar<string>(connectionString, "SELECT status FROM booking.bookings"));
    }

    [Fact]
    public async Task A_reschedule_onto_an_overdue_pending_slot_expires_it_and_moves()
    {
        var connectionString = await MigratedAsync();
        var collector = CollectExpired();
        var overdue = await Created(BookAsync(connectionString, TenAm));
        clock.Now = Start + Reservation.PaymentWindow - TimeSpan.FromMinutes(1);
        var mover = await Created(BookAsync(connectionString, "2030-05-06T14:00:00Z"));
        await Execute(connectionString, $"UPDATE booking.bookings SET status = 'confirmed' WHERE id = '{mover.Id}'");
        Assert.Empty(collector.GetMeasurementSnapshot());

        clock.Now = Start + Reservation.PaymentWindow;
        var result = await RescheduleAsync(connectionString, mover.Id, mover.ClientId, TenAm);

        Assert.True(result.TryGetValue(out var moved), result.Exception?.Message);
        Assert.Equal(DateTimeOffset.Parse(TenAm), moved.StartsAt);
        Assert.Equal("expired", await Scalar<string>(connectionString, $"SELECT status FROM booking.bookings WHERE id = '{overdue.Id}'"));
        var measurement = Assert.Single(collector.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        Assert.Equal(BookingMetrics.InlineExpirySource, measurement.Tags[BookingMetrics.SourceTag]);
    }

    [Fact]
    public async Task A_failed_move_rolls_the_inline_expiry_back_and_records_nothing()
    {
        var connectionString = await MigratedAsync();
        var collector = CollectExpired();
        var overdue = await Created(BookAsync(connectionString, TenAm));
        clock.Now = Start.AddMinutes(1);
        var live = await Created(BookAsync(connectionString, "2030-05-06T11:00:00Z"));
        await Execute(connectionString, $"UPDATE booking.bookings SET status = 'confirmed' WHERE id = '{live.Id}'");
        var mover = await Created(BookAsync(connectionString, "2030-05-06T14:00:00Z"));
        await Execute(connectionString, $"UPDATE booking.bookings SET status = 'confirmed' WHERE id = '{mover.Id}'");
        clock.Now = Start + Reservation.PaymentWindow;

        var result = await RescheduleAsync(connectionString, mover.Id, mover.ClientId, "2030-05-06T10:30:00Z");

        Assert.Equal("booking.conflict.slot_taken", Assert.IsType<BookingException>(result.Exception).Code);
        Assert.Equal("pending", await Scalar<string>(connectionString, $"SELECT status FROM booking.bookings WHERE id = '{overdue.Id}'"));
        Assert.Empty(collector.GetMeasurementSnapshot());
    }

    [Fact]
    public async Task The_conditional_update_cannot_expire_a_booking_confirmed_in_the_meantime()
    {
        var connectionString = await MigratedAsync();
        var created = await Created(BookAsync(connectionString, TenAm));
        var now = Start + Reservation.PaymentWindow;

        await using var confirming = new NpgsqlConnection(connectionString);
        await confirming.OpenAsync();
        await using var transaction = await confirming.BeginTransactionAsync();
        await Execute(confirming, transaction, $"SELECT 1 FROM booking.bookings WHERE id = '{created.Id}' FOR NO KEY UPDATE");

        await using var context = NewContext(connectionString);
        var expiring = new ReservationRepository(context).ExpireOverduePendingAsync(
            Ana, created.StartsAt, created.EndsAt, null, now, default);
        await Task.Delay(500);
        Assert.False(expiring.IsCompleted);

        await Execute(confirming, transaction, $"UPDATE booking.bookings SET status = 'confirmed', version = version + 1 WHERE id = '{created.Id}'");
        await transaction.CommitAsync();

        Assert.Equal(0, await expiring);
        Assert.Equal("confirmed", await Scalar<string>(connectionString, $"SELECT status FROM booking.bookings WHERE id = '{created.Id}'"));
        Assert.Equal(2, await Scalar<int>(connectionString, $"SELECT version FROM booking.bookings WHERE id = '{created.Id}'"));
    }

    [Fact]
    public async Task The_update_ignores_confirmed_and_live_pending_bookings_other_professionals_and_the_excluded_booking()
    {
        var connectionString = await MigratedAsync();
        var overdue = await Created(BookAsync(connectionString, TenAm));
        var now = Start + Reservation.PaymentWindow;
        await using var context = NewContext(connectionString);
        var repository = new ReservationRepository(context);

        var otherProfessional = await repository.ExpireOverduePendingAsync(Guid.NewGuid(), overdue.StartsAt, overdue.EndsAt, null, now, default);
        var notOverdue = await repository.ExpireOverduePendingAsync(Ana, overdue.StartsAt, overdue.EndsAt, null, now.AddSeconds(-1), default);
        var outsideRange = await repository.ExpireOverduePendingAsync(Ana, overdue.EndsAt, overdue.EndsAt.AddHours(1), null, now, default);
        var excluded = await repository.ExpireOverduePendingAsync(Ana, overdue.StartsAt, overdue.EndsAt, overdue.Id, now, default);

        Assert.Equal([0, 0, 0, 0], [otherProfessional, notOverdue, outsideRange, excluded]);
        Assert.Equal("pending", await Scalar<string>(connectionString, $"SELECT status FROM booking.bookings WHERE id = '{overdue.Id}'"));
    }

    private static async Task Execute(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task Execute(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<T> Scalar<T>(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class NoOwnership : IBusinessOwnership
    {
        public Task<bool> IsOwnerOfAsync(Guid businessId, Guid userId, CancellationToken cancellationToken) => Task.FromResult(false);
    }

    private sealed class FakeContract : ISchedulingReadContract
    {
        public Task<SchedulingReadResult> GetSchedulingDataAsync(SchedulingQuery query, CancellationToken cancellationToken) =>
            Task.FromResult(SchedulingReadResult.Found(Data));
    }
}
