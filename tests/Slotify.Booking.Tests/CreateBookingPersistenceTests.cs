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
public class CreateBookingPersistenceTests(PostgresFixture postgres)
{
    private static readonly Guid BusinessId = Guid.NewGuid();
    private static readonly Guid ServiceId = Guid.NewGuid();
    private static readonly Guid ClientId = Guid.NewGuid();
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2030, 5, 1, 12, 0, 0, TimeSpan.Zero);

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

    private static SchedulingData Data(int price) =>
        new(
            "UTC",
            new ServiceSnapshot(ServiceId, "Haircut", 60, price, "BRL", true),
            [new ProfessionalSchedule(Ana, [new CatalogWorkingInterval(DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(17, 0))], [])]);

    private static async Task<Result<CreatedBooking>> Book(string connectionString, FakeContract contract, string startsAt)
    {
        await using var context = NewContext(connectionString);
        var metrics = new BookingMetrics(new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>());
        var handler = new CreateBookingHandler(
            contract,
            new ReservationRepository(context),
            context,
            new IdempotencyKeys(context),
            context,
            new FixedClock(Now),
            metrics,
            NullLogger<CreateBookingHandler>.Instance);
        return await handler.Handle(new CreateBooking(BusinessId, ClientId, ServiceId, Ana, startsAt, "key-" + startsAt), default);
    }

    [Fact]
    public async Task A_booking_is_committed_and_found_by_id()
    {
        var connectionString = await MigratedAsync();
        var contract = new FakeContract(Data(5000));

        var result = await Book(connectionString, contract, "2030-05-06T10:00:00Z");

        Assert.True(result.TryGetValue(out var created));
        Assert.Equal(1L, await Scalar<long>(connectionString, $"SELECT count(*) FROM booking.bookings WHERE id = '{created.Id}' AND status = 'pending' AND expires_at IS NOT NULL AND client_id = '{ClientId}'"));
    }

    [Fact]
    public async Task A_booking_that_starts_exactly_when_another_ends_succeeds_and_a_partial_overlap_is_a_conflict()
    {
        var connectionString = await MigratedAsync();
        var contract = new FakeContract(Data(5000));
        Assert.True((await Book(connectionString, contract, "2030-05-06T10:00:00Z")).IsSuccess);

        var adjacent = await Book(connectionString, contract, "2030-05-06T11:00:00Z");
        var partial = await Book(connectionString, contract, "2030-05-06T11:30:00Z");
        var before = await Book(connectionString, contract, "2030-05-06T09:15:00Z");

        Assert.True(adjacent.IsSuccess);
        Assert.Equal("booking.conflict.slot_taken", Assert.IsType<BookingException>(partial.Exception).Code);
        Assert.Equal("booking.conflict.slot_taken", Assert.IsType<BookingException>(before.Exception).Code);
        Assert.Equal(2L, await Scalar<long>(connectionString, "SELECT count(*) FROM booking.bookings"));
    }

    [Fact]
    public async Task Changing_the_service_price_after_booking_does_not_alter_the_stored_booking()
    {
        var connectionString = await MigratedAsync();
        var contract = new FakeContract(Data(5000));
        var first = (await Book(connectionString, contract, "2030-05-06T10:00:00Z")).TryGetValue(out var firstBooking) ? firstBooking : null;
        Assert.NotNull(first);

        contract.Data = Data(9000) with { Service = new ServiceSnapshot(ServiceId, "Renamed", 30, 9000, "BRL", true) };
        var second = (await Book(connectionString, contract, "2030-05-06T13:00:00Z")).TryGetValue(out var secondBooking) ? secondBooking : null;
        Assert.NotNull(second);

        Assert.Equal(5000, await Scalar<int>(connectionString, $"SELECT price_in_cents FROM booking.bookings WHERE id = '{first.Id}'"));
        Assert.Equal("Haircut", await Scalar<string>(connectionString, $"SELECT service_name FROM booking.bookings WHERE id = '{first.Id}'"));
        Assert.Equal(60, await Scalar<int>(connectionString, $"SELECT duration_minutes FROM booking.bookings WHERE id = '{first.Id}'"));
        Assert.Equal(9000, await Scalar<int>(connectionString, $"SELECT price_in_cents FROM booking.bookings WHERE id = '{second.Id}'"));
        Assert.Equal(30, await Scalar<int>(connectionString, $"SELECT duration_minutes FROM booking.bookings WHERE id = '{second.Id}'"));
    }

    [Fact]
    public async Task A_booked_slot_no_longer_appears_in_the_available_slots_query()
    {
        var connectionString = await MigratedAsync();
        var contract = new FakeContract(Data(5000));
        Assert.True((await Book(connectionString, contract, "2030-05-06T10:00:00Z")).IsSuccess);

        await using var context = NewContext(connectionString);
        var busy = await new ReservationRepository(context).ListBusyPeriodsAsync(
            [Ana],
            new DateTimeOffset(2030, 5, 5, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2030, 5, 8, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2030, 5, 1, 0, 0, 0, TimeSpan.Zero),
            default);

        var period = Assert.Single(busy);
        Assert.Equal(new DateTimeOffset(2030, 5, 6, 10, 0, 0, TimeSpan.Zero), period.Start);
    }

    private static async Task<T> Scalar<T>(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeContract(SchedulingData data) : ISchedulingReadContract
    {
        public SchedulingData Data { get; set; } = data;

        public Task<SchedulingReadResult> GetSchedulingDataAsync(SchedulingQuery query, CancellationToken cancellationToken) =>
            Task.FromResult(SchedulingReadResult.Found(Data));
    }
}
