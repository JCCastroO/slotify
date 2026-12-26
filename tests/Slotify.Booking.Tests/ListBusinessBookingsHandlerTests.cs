using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using OperationResult;
using Slotify.Booking.Application;
using Slotify.Booking.Domain;
using Slotify.Catalog.Contracts;

namespace Slotify.Booking.Tests;

public class ListBusinessBookingsHandlerTests
{
    private const string From = "2030-05-01T00:00:00Z";

    private static readonly Guid BusinessId = Guid.NewGuid();
    private static readonly Guid OwnerId = Guid.NewGuid();
    private static readonly DateTimeOffset Start = new(2030, 5, 6, 9, 0, 0, TimeSpan.Zero);

    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
    private readonly MetricCollector<long> counter;
    private readonly FakeReservations reservations = new();
    private readonly FakeOwnership ownership = new();

    public ListBusinessBookingsHandlerTests()
    {
        counter = new MetricCollector<long>(meterFactory, BookingMetrics.MeterName, BookingMetrics.BusinessBookingListsName);
        ownership.Owners.Add((BusinessId, OwnerId));
    }

    private Task<Result<IReadOnlyList<BookingDetails>>> List(string? from, string? to, Guid? professionalId = null, Guid? business = null, Guid? owner = null) =>
        new ListBusinessBookingsHandler(reservations, ownership, new BookingMetrics(meterFactory), NullLogger<ListBusinessBookingsHandler>.Instance)
            .Handle(new ListBusinessBookings(business ?? BusinessId, owner ?? OwnerId, from, to, professionalId), default);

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
    public async Task The_owner_gets_the_mapped_bookings_and_the_filters_reach_the_repository_in_utc()
    {
        var professional = Guid.NewGuid();
        reservations.Result.Add(Reservation.Create(BusinessId, professional, Guid.NewGuid(), Guid.NewGuid(), Start, new BookedService("Cut", 60, 0, "BRL"), Start.AddDays(-1)));

        var result = await List("2030-05-01T00:00:00-03:00", "2030-05-31T00:00:00-03:00", professional);

        Assert.True(result.TryGetValue(out var items));
        var booking = Assert.Single(items);
        Assert.Equal(BusinessId, booking.BusinessId);
        Assert.Equal("confirmed", booking.Status);
        Assert.Equal(BusinessId, reservations.AskedBusiness);
        Assert.Equal(professional, reservations.AskedProfessional);
        Assert.Equal(new DateTimeOffset(2030, 5, 1, 3, 0, 0, TimeSpan.Zero), reservations.AskedFrom!.Value.ToUniversalTime());
        Assert.Equal(new DateTimeOffset(2030, 5, 31, 3, 0, 0, TimeSpan.Zero), reservations.AskedTo!.Value.ToUniversalTime());
        AssertCounted("success");
    }

    [Fact]
    public async Task Without_a_professional_filter_none_is_passed()
    {
        var result = await List(From, "2030-05-10T00:00:00Z");

        Assert.True(result.TryGetValue(out var items));
        Assert.Empty(items);
        Assert.True(reservations.Asked);
        Assert.Null(reservations.AskedProfessional);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_foreign_or_unknown_business_is_not_found_and_nothing_is_read(bool otherOwner)
    {
        var result = otherOwner
            ? await List(From, "2030-05-10T00:00:00Z", owner: Guid.NewGuid())
            : await List(From, "2030-05-10T00:00:00Z", business: Guid.NewGuid());

        Assert.Equal("booking.not_found.business", Code(result));
        Assert.False(reservations.Asked);
        AssertCounted("business_not_found");
    }

    [Theory]
    [InlineData(null, "2030-05-10T00:00:00Z")]
    [InlineData(From, null)]
    [InlineData("2030-05-01", "2030-05-10T00:00:00Z")]
    [InlineData(From, "not-a-date")]
    [InlineData("2030-05-10T00:00:00Z", "2030-05-10T00:00:00Z")]
    [InlineData("2030-05-10T00:00:00Z", "2030-05-09T00:00:00Z")]
    public async Task A_missing_malformed_or_descending_range_is_invalid_range_and_nothing_is_read(string? from, string? to)
    {
        var result = await List(from, to);

        Assert.Equal("booking.validation.invalid_range", Code(result));
        Assert.False(reservations.Asked);
        AssertCounted("invalid_range");
    }

    [Fact]
    public async Task Exactly_31_days_is_allowed()
    {
        var result = await List(From, "2030-06-01T00:00:00Z");

        Assert.True(result.IsSuccess);
        AssertCounted("success");
    }

    [Fact]
    public async Task More_than_31_days_is_range_too_long_and_nothing_is_read()
    {
        var result = await List(From, "2030-06-01T00:00:01Z");

        Assert.Equal("booking.validation.range_too_long", Code(result));
        Assert.False(reservations.Asked);
        AssertCounted("range_too_long");
    }

    private sealed class FakeOwnership : IBusinessOwnership
    {
        public HashSet<(Guid Business, Guid User)> Owners { get; } = [];

        public Task<bool> IsOwnerOfAsync(Guid businessId, Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(Owners.Contains((businessId, userId)));
    }

    private sealed class FakeReservations : IReservationRepository
    {
        public List<Reservation> Result { get; } = [];

        public bool Asked { get; private set; }

        public Guid? AskedBusiness { get; private set; }

        public Guid? AskedProfessional { get; private set; }

        public DateTimeOffset? AskedFrom { get; private set; }

        public DateTimeOffset? AskedTo { get; private set; }

        public void Add(Reservation reservation) => throw new NotSupportedException();

        public Task<IReadOnlyList<Reservation>> ListByBusinessAsync(Guid businessId, Guid? professionalId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
        {
            Asked = true;
            AskedBusiness = businessId;
            AskedProfessional = professionalId;
            AskedFrom = from;
            AskedTo = to;
            return Task.FromResult<IReadOnlyList<Reservation>>(Result);
        }

        public Task<IReadOnlyList<Reservation>> ListByClientAsync(Guid clientId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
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
