using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using OperationResult;
using Slotify.Booking.Application;
using Slotify.Booking.Domain;
using Slotify.Catalog.Contracts;

namespace Slotify.Booking.Tests;

public class GetBookingHandlerTests
{
    private static readonly Guid ClientId = Guid.NewGuid();
    private static readonly Guid OwnerId = Guid.NewGuid();
    private static readonly Guid BusinessId = Guid.NewGuid();
    private static readonly DateTimeOffset Start = new(2030, 5, 6, 9, 0, 0, TimeSpan.Zero);

    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
    private readonly MetricCollector<long> counter;
    private readonly FakeReservations reservations = new();
    private readonly FakeOwnership ownership = new();
    private readonly Reservation stored;

    public GetBookingHandlerTests()
    {
        counter = new MetricCollector<long>(meterFactory, BookingMetrics.MeterName, BookingMetrics.BookingsReadName);
        stored = Reservation.Create(BusinessId, Guid.NewGuid(), Guid.NewGuid(), ClientId, Start, new BookedService("Cut", 60, 5000, "BRL"), Start.AddDays(-1));
        reservations.Stored.Add(stored);
        ownership.Owners.Add((BusinessId, OwnerId));
    }

    private Task<Result<BookingDetails>> Get(Guid bookingId, Guid userId) =>
        new GetBookingHandler(reservations, ownership, new BookingMetrics(meterFactory), NullLogger<GetBookingHandler>.Instance)
            .Handle(new GetBooking(bookingId, userId), default);

    private void AssertCounted(string outcome)
    {
        var measurement = Assert.Single(counter.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        var tag = Assert.Single(measurement.Tags);
        Assert.Equal("outcome", tag.Key);
        Assert.Equal(outcome, tag.Value);
    }

    private static string Code(Result<BookingDetails> result) =>
        Assert.IsType<BookingException>(result.Exception).Code;

    [Fact]
    public async Task The_client_of_the_booking_gets_it_without_asking_the_catalog()
    {
        var result = await Get(stored.Id, ClientId);

        Assert.True(result.TryGetValue(out var booking));
        Assert.Equal(stored.Id, booking.Id);
        Assert.Equal(ClientId, booking.ClientId);
        Assert.Equal(BusinessId, booking.BusinessId);
        Assert.Equal("Cut", booking.ServiceName);
        Assert.Equal(60, booking.DurationMinutes);
        Assert.Equal(5000, booking.PriceInCents);
        Assert.Equal("BRL", booking.Currency);
        Assert.Equal("pending", booking.Status);
        Assert.Equal(Start, booking.StartsAt);
        Assert.Equal(Start.AddHours(1), booking.EndsAt);
        Assert.Equal(0, ownership.Calls);
        AssertCounted("success");
    }

    [Fact]
    public async Task The_owner_of_the_business_gets_the_booking()
    {
        var result = await Get(stored.Id, OwnerId);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, ownership.Calls);
        AssertCounted("success");
    }

    [Fact]
    public async Task Another_user_gets_not_found_and_it_is_counted()
    {
        var result = await Get(stored.Id, Guid.NewGuid());

        Assert.Equal("booking.not_found.booking", Code(result));
        AssertCounted("not_found");
    }

    [Fact]
    public async Task The_owner_of_another_business_gets_not_found()
    {
        var otherOwner = Guid.NewGuid();
        ownership.Owners.Add((Guid.NewGuid(), otherOwner));

        var result = await Get(stored.Id, otherOwner);

        Assert.Equal("booking.not_found.booking", Code(result));
    }

    [Fact]
    public async Task An_unknown_booking_gets_the_same_not_found_as_an_unauthorized_caller()
    {
        var unknown = await Get(Guid.NewGuid(), ClientId);
        var forbidden = await Get(stored.Id, Guid.NewGuid());

        Assert.Same(unknown.Exception, forbidden.Exception);
    }

    private sealed class FakeOwnership : IBusinessOwnership
    {
        public HashSet<(Guid Business, Guid User)> Owners { get; } = [];

        public int Calls { get; private set; }

        public Task<bool> IsOwnerOfAsync(Guid businessId, Guid userId, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Owners.Contains((businessId, userId)));
        }
    }

    private sealed class FakeReservations : IReservationRepository
    {
        public List<Reservation> Stored { get; } = [];

        public void Add(Reservation reservation) => throw new NotSupportedException();

        public Task<IReadOnlyList<Reservation>> ListByBusinessAsync(Guid businessId, Guid? professionalId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Reservation?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Stored.FirstOrDefault(reservation => reservation.Id == id));

        public Task<IReadOnlyList<Reservation>> ListByClientAsync(Guid clientId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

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
