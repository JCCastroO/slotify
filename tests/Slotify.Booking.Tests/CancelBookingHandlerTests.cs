using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using OperationResult;
using Slotify.Booking.Application;
using Slotify.Booking.Domain;
using Slotify.Catalog.Contracts;

namespace Slotify.Booking.Tests;

public class CancelBookingHandlerTests
{
    private static readonly Guid ClientId = Guid.NewGuid();
    private static readonly Guid OwnerId = Guid.NewGuid();
    private static readonly Guid BusinessId = Guid.NewGuid();
    private static readonly DateTimeOffset Start = new(2030, 5, 6, 12, 0, 0, TimeSpan.Zero);

    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
    private readonly MetricCollector<long> counter;
    private readonly FakeReservations reservations = new();
    private readonly FakeOwnership ownership = new();
    private readonly FakeUnitOfWork unitOfWork = new();
    private readonly Reservation stored;
    private DateTimeOffset now = Start.AddDays(-1);

    public CancelBookingHandlerTests()
    {
        counter = new MetricCollector<long>(meterFactory, BookingMetrics.MeterName, BookingMetrics.BookingsCancelledName);
        stored = Reservation.Create(BusinessId, Guid.NewGuid(), Guid.NewGuid(), ClientId, Start, new BookedService("Cut", 60, 0, "BRL"), Start.AddDays(-2));
        reservations.Stored.Add(stored);
        ownership.Owners.Add((BusinessId, OwnerId));
    }

    private Task<Result> Cancel(Guid bookingId, Guid userId) =>
        new CancelBookingHandler(
            reservations,
            ownership,
            new PassThroughTransactions(),
            unitOfWork,
            new FixedClock(() => now),
            new BookingMetrics(meterFactory),
            NullLogger<CancelBookingHandler>.Instance).Handle(new CancelBooking(bookingId, userId), default);

    private void AssertCounted(string outcome, string? actor)
    {
        var measurement = Assert.Single(counter.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        Assert.Equal(outcome, measurement.Tags["outcome"]);
        if (actor is null)
        {
            Assert.False(measurement.Tags.ContainsKey("actor"));
        }
        else
        {
            Assert.Equal(actor, measurement.Tags["actor"]);
        }
    }

    private static string Code(Result result) => Assert.IsType<BookingException>(result.Exception).Code;

    [Fact]
    public async Task The_client_cancels_its_booking_and_it_is_saved_and_counted_with_the_client_actor()
    {
        var result = await Cancel(stored.Id, ClientId);

        Assert.True(result.IsSuccess);
        Assert.Equal(ReservationStatus.Cancelled, stored.Status);
        Assert.Equal(ClientId, stored.CancelledBy);
        Assert.Equal(1, unitOfWork.Saves);
        Assert.Equal(1, reservations.Locks);
        AssertCounted("cancelled", "client");
    }

    [Fact]
    public async Task The_owner_cancels_inside_the_client_window_and_it_is_counted_with_the_owner_actor()
    {
        now = Start.AddMinutes(-30);

        var result = await Cancel(stored.Id, OwnerId);

        Assert.True(result.IsSuccess);
        Assert.Equal(OwnerId, stored.CancelledBy);
        AssertCounted("cancelled", "owner");
    }

    [Fact]
    public async Task The_client_inside_the_two_hour_window_is_rejected_and_nothing_is_saved()
    {
        now = Start.AddMinutes(-119);

        var result = await Cancel(stored.Id, ClientId);

        Assert.Equal("booking.business.change_window_closed", Code(result));
        Assert.Equal(ReservationStatus.Confirmed, stored.Status);
        Assert.Equal(0, unitOfWork.Saves);
        AssertCounted("change_window_closed", "client");
    }

    [Fact]
    public async Task A_repeated_cancel_succeeds_without_writing_and_keeps_the_first_actor()
    {
        Assert.True((await Cancel(stored.Id, ClientId)).IsSuccess);

        var again = await Cancel(stored.Id, OwnerId);

        Assert.True(again.IsSuccess);
        Assert.Equal(ClientId, stored.CancelledBy);
        Assert.Equal(2, stored.Version);
        Assert.Equal(1, unitOfWork.Saves);
        Assert.Equal(["cancelled", "unchanged"], counter.GetMeasurementSnapshot().Select(m => (string)m.Tags["outcome"]!).ToArray());
    }

    [Fact]
    public async Task Another_client_a_professional_and_an_unknown_booking_all_get_the_same_not_found()
    {
        var otherClient = await Cancel(stored.Id, Guid.NewGuid());
        var professional = await Cancel(stored.Id, stored.ProfessionalId);
        var unknown = await Cancel(Guid.NewGuid(), ClientId);

        Assert.Equal("booking.not_found.booking", Code(otherClient));
        Assert.Same(otherClient.Exception, professional.Exception);
        Assert.Same(otherClient.Exception, unknown.Exception);
        Assert.Equal(ReservationStatus.Confirmed, stored.Status);
        Assert.Equal(0, reservations.Locks);
        Assert.All(counter.GetMeasurementSnapshot(), m =>
        {
            Assert.Equal("not_found", m.Tags["outcome"]);
            Assert.False(m.Tags.ContainsKey("actor"));
        });
    }

    [Fact]
    public async Task The_owner_of_another_business_gets_not_found()
    {
        var otherOwner = Guid.NewGuid();
        ownership.Owners.Add((Guid.NewGuid(), otherOwner));

        var result = await Cancel(stored.Id, otherOwner);

        Assert.Equal("booking.not_found.booking", Code(result));
    }

    [Fact]
    public async Task An_owner_who_is_also_the_client_gets_the_owner_rules()
    {
        ownership.Owners.Add((BusinessId, ClientId));
        now = Start.AddMinutes(-30);

        var result = await Cancel(stored.Id, ClientId);

        Assert.True(result.IsSuccess);
        AssertCounted("cancelled", "owner");
    }

    [Fact]
    public async Task An_expired_booking_is_a_conflict_counted_with_its_actor()
    {
        var expired = Expired();

        var result = await Cancel(expired.Id, ClientId);

        Assert.Equal("booking.conflict.booking_not_active", Code(result));
        AssertCounted("booking_not_active", "client");
    }

    [Fact]
    public async Task A_booking_that_already_started_is_rejected_for_the_owner()
    {
        now = Start.AddMinutes(1);

        var result = await Cancel(stored.Id, OwnerId);

        Assert.Equal("booking.business.booking_already_started", Code(result));
        AssertCounted("booking_already_started", "owner");
    }

    [Fact]
    public async Task A_booking_deleted_after_the_pre_read_is_not_found_without_an_actor_tag()
    {
        reservations.HideFromLock = true;

        var result = await Cancel(stored.Id, ClientId);

        Assert.Equal("booking.not_found.booking", Code(result));
        Assert.Equal(1, reservations.Locks);
        Assert.Equal(0, unitOfWork.Saves);
        AssertCounted("not_found", null);
    }

    [Theory]
    [InlineData(ReservationStatus.Confirmed, "confirmed")]
    [InlineData(ReservationStatus.Pending, "pending")]
    public async Task A_cancel_counts_one_transition_from_the_previous_status_to_cancelled(ReservationStatus status, string from)
    {
        typeof(Reservation).GetProperty(nameof(Reservation.Status))!.SetValue(stored, status);
        var transitions = new MetricCollector<long>(meterFactory, BookingMetrics.MeterName, BookingMetrics.BookingTransitionsName);

        var result = await Cancel(stored.Id, ClientId);

        Assert.True(result.IsSuccess);
        var measurement = Assert.Single(transitions.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        Assert.Equal(from, measurement.Tags["from"]);
        Assert.Equal("cancelled", measurement.Tags["to"]);
    }

    [Fact]
    public async Task A_pending_booking_is_cancelled_by_the_client_inside_the_two_hour_window()
    {
        typeof(Reservation).GetProperty(nameof(Reservation.Status))!.SetValue(stored, ReservationStatus.Pending);
        now = Start.AddMinutes(-10);

        var result = await Cancel(stored.Id, ClientId);

        Assert.True(result.IsSuccess);
        Assert.Equal(ReservationStatus.Cancelled, stored.Status);
        AssertCounted("cancelled", "client");
    }

    [Fact]
    public async Task A_repeated_cancel_and_a_refused_cancel_count_no_transition()
    {
        var transitions = new MetricCollector<long>(meterFactory, BookingMetrics.MeterName, BookingMetrics.BookingTransitionsName);
        Assert.True((await Cancel(stored.Id, ClientId)).IsSuccess);
        await Cancel(stored.Id, ClientId);
        now = Start.AddMinutes(1);
        var other = Reservation.Create(BusinessId, Guid.NewGuid(), Guid.NewGuid(), ClientId, Start, new BookedService("Cut", 60, 0, "BRL"), Start.AddDays(-2));
        reservations.Stored.Add(other);
        await Cancel(other.Id, ClientId);

        Assert.Single(transitions.GetMeasurementSnapshot());
    }

    private Reservation Expired()
    {
        var reservation = Reservation.Create(BusinessId, Guid.NewGuid(), Guid.NewGuid(), ClientId, Start, new BookedService("Cut", 60, 0, "BRL"), Start.AddDays(-2));
        typeof(Reservation).GetProperty(nameof(Reservation.Status))!.SetValue(reservation, ReservationStatus.Expired);
        reservations.Stored.Add(reservation);
        return reservation;
    }

    private sealed class FixedClock(Func<DateTimeOffset> now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now();
    }

    private sealed class PassThroughTransactions : IBookingTransactions
    {
        public Task<Result<T>> ExecuteAsync<T>(
            Func<CancellationToken, Task<Result<T>>> work,
            Func<T, CancellationToken, Task<bool>>? verifySucceeded,
            CancellationToken cancellationToken) => work(cancellationToken);
    }

    private sealed class FakeUnitOfWork : IBookingUnitOfWork
    {
        public int Saves { get; private set; }

        public Task<Result> SaveChangesAsync(CancellationToken cancellationToken)
        {
            Saves++;
            return Task.FromResult(Result.Success());
        }
    }

    private sealed class FakeOwnership : IBusinessOwnership
    {
        public HashSet<(Guid Business, Guid User)> Owners { get; } = [];

        public Task<bool> IsOwnerOfAsync(Guid businessId, Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(Owners.Contains((businessId, userId)));
    }

    private sealed class FakeReservations : IReservationRepository
    {
        public List<Reservation> Stored { get; } = [];

        public int Locks { get; private set; }

        public bool HideFromLock { get; set; }

        public void Add(Reservation reservation) => throw new NotSupportedException();

        public Task<Reservation?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Stored.FirstOrDefault(reservation => reservation.Id == id));

        public Task<Reservation?> GetForUpdateAsync(Guid id, CancellationToken cancellationToken)
        {
            Locks++;
            return HideFromLock ? Task.FromResult<Reservation?>(null) : Task.FromResult(Stored.FirstOrDefault(reservation => reservation.Id == id));
        }

        public Task<IReadOnlyList<Reservation>> ListByBusinessAsync(Guid businessId, Guid? professionalId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Reservation>> ListByClientAsync(Guid clientId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> HasActiveOverlapAsync(Guid professionalId, DateTimeOffset start, DateTimeOffset end, Guid? excludingBookingId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<int> ExpireOverduePendingAsync(Guid professionalId, DateTimeOffset start, DateTimeOffset end, Guid? excludingBookingId, DateTimeOffset now, CancellationToken cancellationToken) =>
            Task.FromResult(0);

        public Task<int> ExpireAllOverduePendingAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task LockProfessionalAsync(Guid professionalId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<BusyPeriod>> ListBusyPeriodsAsync(
            IReadOnlyCollection<Guid> professionalIds,
            DateTimeOffset from,
            DateTimeOffset to, DateTimeOffset now,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
