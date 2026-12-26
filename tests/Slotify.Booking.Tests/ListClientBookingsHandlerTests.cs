using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using OperationResult;
using Slotify.Booking.Application;
using Slotify.Booking.Domain;

namespace Slotify.Booking.Tests;

public class ListClientBookingsHandlerTests
{
    private const string From = "2030-05-01T00:00:00Z";

    private static readonly Guid ClientId = Guid.NewGuid();
    private static readonly DateTimeOffset Start = new(2030, 5, 6, 9, 0, 0, TimeSpan.Zero);

    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
    private readonly MetricCollector<long> counter;
    private readonly FakeReservations reservations = new();

    public ListClientBookingsHandlerTests() =>
        counter = new MetricCollector<long>(meterFactory, BookingMetrics.MeterName, BookingMetrics.BookingListsName);

    private Task<Result<IReadOnlyList<BookingDetails>>> List(string? from, string? to, Guid? clientId = null) =>
        new ListClientBookingsHandler(reservations, new BookingMetrics(meterFactory), NullLogger<ListClientBookingsHandler>.Instance)
            .Handle(new ListClientBookings(clientId ?? ClientId, from, to), default);

    private void AssertCounted(string outcome)
    {
        var measurement = Assert.Single(counter.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        var tag = Assert.Single(measurement.Tags);
        Assert.Equal("outcome", tag.Key);
        Assert.Equal(outcome, tag.Value);
    }

    private static string Code(Result<IReadOnlyList<BookingDetails>> result) =>
        Assert.IsType<BookingException>(result.Exception).Code;

    [Fact]
    public async Task A_valid_range_returns_the_mapped_bookings_and_asks_for_the_caller_and_the_utc_range()
    {
        reservations.Result.Add(Reservation.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), ClientId, Start, new BookedService("Cut", 60, 0, "BRL"), Start.AddDays(-1)));

        var result = await List("2030-05-01T00:00:00-03:00", "2030-05-31T00:00:00-03:00");

        Assert.True(result.TryGetValue(out var items));
        var booking = Assert.Single(items);
        Assert.Equal(ClientId, booking.ClientId);
        Assert.Equal("Cut", booking.ServiceName);
        Assert.Equal("confirmed", booking.Status);
        Assert.Equal(ClientId, reservations.AskedClient);
        Assert.Equal(new DateTimeOffset(2030, 5, 1, 3, 0, 0, TimeSpan.Zero), reservations.AskedFrom!.Value.ToUniversalTime());
        AssertCounted("success");
    }

    [Fact]
    public async Task No_bookings_is_an_empty_success()
    {
        var result = await List(From, "2030-05-10T00:00:00Z");

        Assert.True(result.TryGetValue(out var items));
        Assert.Empty(items);
    }

    [Theory]
    [InlineData(null, "2030-05-10T00:00:00Z")]
    [InlineData(From, null)]
    [InlineData(null, null)]
    [InlineData("", "2030-05-10T00:00:00Z")]
    [InlineData("2030-05-01", "2030-05-10T00:00:00Z")]
    [InlineData("2030-05-01T00:00:00", "2030-05-10T00:00:00Z")]
    [InlineData(From, "not-a-date")]
    public async Task A_missing_or_malformed_bound_is_invalid_range_and_nothing_is_read(string? from, string? to)
    {
        var result = await List(from, to);

        Assert.Equal("booking.validation.invalid_range", Code(result));
        Assert.False(reservations.Asked);
        AssertCounted("invalid_range");
    }

    [Theory]
    [InlineData("2030-05-10T00:00:00Z", "2030-05-10T00:00:00Z")]
    [InlineData("2030-05-10T00:00:00Z", "2030-05-09T00:00:00Z")]
    public async Task To_not_after_from_is_invalid_range(string from, string to)
    {
        var result = await List(from, to);

        Assert.Equal("booking.validation.invalid_range", Code(result));
        Assert.False(reservations.Asked);
    }

    [Fact]
    public async Task Exactly_90_days_is_allowed()
    {
        var result = await List(From, "2030-07-30T00:00:00Z");

        Assert.True(result.IsSuccess);
        AssertCounted("success");
    }

    [Fact]
    public async Task More_than_90_days_is_range_too_long_and_nothing_is_read()
    {
        var result = await List(From, "2030-07-30T00:00:01Z");

        Assert.Equal("booking.validation.range_too_long", Code(result));
        Assert.False(reservations.Asked);
        AssertCounted("range_too_long");
    }

    private sealed class FakeReservations : IReservationRepository
    {
        public List<Reservation> Result { get; } = [];

        public bool Asked { get; private set; }

        public Guid? AskedClient { get; private set; }

        public DateTimeOffset? AskedFrom { get; private set; }

        public void Add(Reservation reservation) => throw new NotSupportedException();

        public Task<IReadOnlyList<Reservation>> ListByClientAsync(Guid clientId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
        {
            Asked = true;
            AskedClient = clientId;
            AskedFrom = from;
            return Task.FromResult<IReadOnlyList<Reservation>>(Result);
        }

        public Task<IReadOnlyList<Reservation>> ListByBusinessAsync(Guid businessId, Guid? professionalId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Reservation?> GetByIdAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Reservation?> GetForUpdateAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> HasActiveOverlapAsync(Guid professionalId, DateTimeOffset start, DateTimeOffset end, Guid? excludingBookingId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<int> ExpireOverduePendingAsync(Guid professionalId, DateTimeOffset start, DateTimeOffset end, Guid? excludingBookingId, DateTimeOffset now, CancellationToken cancellationToken) =>
            Task.FromResult(0);

        public Task<int> ExpireAllOverduePendingAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task LockProfessionalAsync(Guid professionalId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<IReadOnlyList<BusyPeriod>> ListBusyPeriodsAsync(
            IReadOnlyCollection<Guid> professionalIds,
            DateTimeOffset from,
            DateTimeOffset to, DateTimeOffset now,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
