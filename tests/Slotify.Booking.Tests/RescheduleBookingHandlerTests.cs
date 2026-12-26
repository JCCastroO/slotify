using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using OperationResult;
using Slotify.Booking.Application;
using Slotify.Booking.Domain;
using Slotify.Catalog.Contracts;
using CatalogWorkingInterval = Slotify.Catalog.Contracts.WorkingInterval;

namespace Slotify.Booking.Tests;

public class RescheduleBookingHandlerTests
{
    private static readonly Guid ClientId = Guid.NewGuid();
    private static readonly Guid OwnerId = Guid.NewGuid();
    private static readonly Guid BusinessId = Guid.NewGuid();
    private static readonly Guid ServiceId = Guid.NewGuid();
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly Guid Bia = Guid.NewGuid();
    private static readonly DateTimeOffset Start = new(2030, 5, 6, 12, 0, 0, TimeSpan.Zero);

    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
    private readonly MetricCollector<long> counter;
    private readonly FakeReservations reservations = new();
    private readonly FakeOwnership ownership = new();
    private readonly FakeUnitOfWork unitOfWork = new();
    private readonly FakeContract contract = new();
    private readonly Reservation stored;
    private DateTimeOffset now = Start.AddDays(-5);
    private IBookingTransactions transactions = new PassThroughTransactions();

    public RescheduleBookingHandlerTests()
    {
        counter = new MetricCollector<long>(meterFactory, BookingMetrics.MeterName, BookingMetrics.BookingsRescheduledName);
        stored = NewBooking(Ana, Start);
        reservations.Stored.Add(stored);
        ownership.Owners.Add((BusinessId, OwnerId));
    }

    private static Reservation NewBooking(Guid professionalId, DateTimeOffset start) =>
        Reservation.Create(BusinessId, professionalId, ServiceId, ClientId, start, new BookedService("Cut", 60, 0, "BRL"), start.AddDays(-10));

    private Task<Result<BookingDetails>> Reschedule(string? startsAt, Guid? professionalId = null, Guid? userId = null, Guid? bookingId = null) =>
        new RescheduleBookingHandler(
            contract,
            reservations,
            ownership,
            transactions,
            unitOfWork,
            new FixedClock(() => now),
            new BookingMetrics(meterFactory),
            NullLogger<RescheduleBookingHandler>.Instance)
            .Handle(new RescheduleBooking(bookingId ?? stored.Id, userId ?? ClientId, startsAt, professionalId), default);

    private static string At(int hour, int minute = 0) => new DateTimeOffset(2030, 5, 6, hour, minute, 0, TimeSpan.Zero).ToString("O");

    private static string Code(Result<BookingDetails> result) => Assert.IsType<BookingException>(result.Exception).Code;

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

    [Fact]
    public async Task A_move_of_15_minutes_inside_its_own_slot_succeeds_ignoring_its_own_period()
    {
        var result = await Reschedule(At(12, 15));

        Assert.True(result.TryGetValue(out var details), result.Exception?.Message);
        Assert.Equal(Start.AddMinutes(15), details.StartsAt);
        Assert.Equal(Start.AddMinutes(75), details.EndsAt);
        Assert.Equal(stored.Id, details.Id);
        Assert.Equal(2, stored.Version);
        Assert.Equal(1, unitOfWork.Saves);
        Assert.Equal(stored.Id, reservations.LastExcludedId);
        AssertCounted("rescheduled", "client");
    }

    [Fact]
    public async Task A_taken_target_is_slot_taken_and_nothing_is_saved()
    {
        reservations.Stored.Add(NewBooking(Ana, Start.AddHours(2)));

        var result = await Reschedule(At(14, 30));

        Assert.Equal("booking.conflict.slot_taken", Code(result));
        Assert.Equal(0, unitOfWork.Saves);
        AssertCounted("slot_taken", "client");
    }

    [Fact]
    public async Task A_constraint_violation_on_save_is_slot_taken()
    {
        unitOfWork.Failure = BookingErrors.SlotTaken;

        var result = await Reschedule(At(13));

        Assert.Equal("booking.conflict.slot_taken", Code(result));
        Assert.Equal(1, unitOfWork.Saves);
        AssertCounted("slot_taken", "client");
    }

    [Fact]
    public async Task The_window_is_measured_against_the_current_start_so_a_close_target_is_allowed()
    {
        now = Start.AddHours(-3);

        var result = await Reschedule(At(10));

        Assert.True(result.IsSuccess, result.Exception?.Message);
        Assert.Equal(Start.AddHours(-2), stored.StartsAt);
        AssertCounted("rescheduled", "client");
    }

    [Fact]
    public async Task A_client_inside_two_hours_of_the_current_start_is_rejected_even_for_a_far_target()
    {
        now = Start.AddMinutes(-119);

        var result = await Reschedule(At(16));

        Assert.Equal("booking.business.change_window_closed", Code(result));
        Assert.Equal(0, unitOfWork.Saves);
        AssertCounted("change_window_closed", "client");
    }

    [Fact]
    public async Task A_client_exactly_two_hours_before_the_current_start_is_allowed()
    {
        now = Start.AddHours(-2);

        var result = await Reschedule(At(16));

        Assert.True(result.IsSuccess, result.Exception?.Message);
    }

    [Fact]
    public async Task The_owner_moves_inside_the_client_window_with_the_owner_actor()
    {
        now = Start.AddMinutes(-30);

        var result = await Reschedule(At(16), userId: OwnerId);

        Assert.True(result.IsSuccess, result.Exception?.Message);
        AssertCounted("rescheduled", "owner");
    }

    [Fact]
    public async Task A_booking_that_already_started_cannot_be_moved()
    {
        now = Start.AddMinutes(1);

        var result = await Reschedule(At(16), userId: OwnerId);

        Assert.Equal("booking.business.booking_already_started", Code(result));
        AssertCounted("booking_already_started", "owner");
    }

    [Theory]
    [InlineData(8, 0)]
    [InlineData(12, 10)]
    [InlineData(16, 30)]
    public async Task A_target_outside_the_offered_slots_is_slot_not_offered(int hour, int minute)
    {
        var result = await Reschedule(At(hour, minute));

        Assert.Equal("booking.business.slot_not_offered", Code(result));
        Assert.Equal(0, reservations.Locks);
        AssertCounted("slot_not_offered", "client");
    }

    [Fact]
    public async Task A_target_in_the_past_is_slot_not_offered()
    {
        now = Start.AddHours(-1);

        var result = await Reschedule(At(10), userId: OwnerId);

        Assert.Equal("booking.business.slot_not_offered", Code(result));
    }

    [Fact]
    public async Task A_target_on_a_day_off_is_slot_not_offered()
    {
        contract.DaysOff = [new DayOffRange(new DateOnly(2030, 5, 6), new DateOnly(2030, 5, 6))];

        var result = await Reschedule(At(14));

        Assert.Equal("booking.business.slot_not_offered", Code(result));
    }

    [Fact]
    public async Task The_stored_duration_is_used_not_the_current_service_duration()
    {
        contract.ServiceDuration = 30;

        var result = await Reschedule(At(16, 30));

        Assert.Equal("booking.business.slot_not_offered", Code(result));
    }

    [Fact]
    public async Task The_same_time_and_professional_returns_the_booking_and_changes_nothing()
    {
        var result = await Reschedule(At(12));

        Assert.True(result.TryGetValue(out var details));
        Assert.Equal(Start, details.StartsAt);
        Assert.Equal(1, stored.Version);
        Assert.Equal(0, unitOfWork.Saves);
        AssertCounted("unchanged", "client");
    }

    [Fact]
    public async Task The_same_target_is_unchanged_even_when_the_client_window_is_closed()
    {
        now = Start.AddHours(-1);

        var result = await Reschedule(At(12), Ana);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, stored.Version);
        AssertCounted("unchanged", "client");
    }

    [Fact]
    public async Task A_rerun_after_an_unknown_commit_returns_unchanged_without_a_second_write()
    {
        transactions = new RunTwiceTransactions();

        var result = await Reschedule(At(14));

        Assert.True(result.TryGetValue(out var details));
        Assert.Equal(Start.AddHours(2), details.StartsAt);
        Assert.Equal(2, stored.Version);
        Assert.Equal(1, unitOfWork.Saves);
        AssertCounted("unchanged", "client");
    }

    [Fact]
    public async Task The_booking_can_move_to_another_professional()
    {
        var result = await Reschedule(At(12), Bia);

        Assert.True(result.TryGetValue(out var details), result.Exception?.Message);
        Assert.Equal(Bia, details.ProfessionalId);
        Assert.Equal(2, stored.Version);
    }

    [Fact]
    public async Task A_taken_slot_of_another_professional_does_not_block_the_move()
    {
        reservations.Stored.Add(NewBooking(Ana, Start.AddHours(2)));

        var result = await Reschedule(At(14), Bia);

        Assert.True(result.IsSuccess, result.Exception?.Message);
    }

    [Fact]
    public async Task Another_user_and_an_unknown_booking_get_the_same_not_found_without_an_actor_tag()
    {
        var other = await Reschedule(At(14), userId: Guid.NewGuid());
        var unknown = await Reschedule(At(14), bookingId: Guid.NewGuid());

        Assert.Equal("booking.not_found.booking", Code(other));
        Assert.Same(other.Exception, unknown.Exception);
        Assert.Equal(0, reservations.Locks);
        Assert.Equal(0, contract.Calls);
        Assert.All(counter.GetMeasurementSnapshot(), m =>
        {
            Assert.Equal("not_found", m.Tags["outcome"]);
            Assert.False(m.Tags.ContainsKey("actor"));
        });
    }

    [Fact]
    public async Task A_booking_gone_after_the_pre_read_is_not_found_without_an_actor_tag()
    {
        reservations.HideFromLock = true;

        var result = await Reschedule(At(14));

        Assert.Equal("booking.not_found.booking", Code(result));
        Assert.Equal(0, unitOfWork.Saves);
        AssertCounted("not_found", null);
    }

    [Theory]
    [InlineData(ReservationStatus.Expired)]
    [InlineData(ReservationStatus.Pending)]
    public async Task A_booking_that_is_not_confirmed_is_not_active(ReservationStatus status)
    {
        typeof(Reservation).GetProperty(nameof(Reservation.Status))!.SetValue(stored, status);

        var result = await Reschedule(At(14));

        Assert.Equal("booking.conflict.booking_not_active", Code(result));
        AssertCounted("booking_not_active", "client");
    }

    [Fact]
    public async Task A_cancelled_booking_is_not_active()
    {
        Assert.True(stored.Cancel(ClientId, BookingActor.Client, now).IsSuccess);

        var result = await Reschedule(At(14));

        Assert.Equal("booking.conflict.booking_not_active", Code(result));
        AssertCounted("booking_not_active", "client");
    }

    [Theory]
    [InlineData(SchedulingReadStatus.ServiceInactive, "booking.conflict.item_inactive", "item_inactive")]
    [InlineData(SchedulingReadStatus.ProfessionalInactive, "booking.conflict.item_inactive", "item_inactive")]
    [InlineData(SchedulingReadStatus.ProfessionalDoesNotOfferService, "booking.business.service_not_offered", "service_not_offered")]
    [InlineData(SchedulingReadStatus.ProfessionalNotFound, "booking.not_found.professional", "professional_not_found")]
    [InlineData(SchedulingReadStatus.ServiceNotFound, "booking.not_found.service", "service_not_found")]
    [InlineData(SchedulingReadStatus.BusinessNotFound, "booking.not_found.business", "business_not_found")]
    public async Task A_catalog_failure_maps_to_its_error_and_never_opens_the_transaction(SchedulingReadStatus status, string code, string outcome)
    {
        contract.Status = status;

        var result = await Reschedule(At(14));

        Assert.Equal(code, Code(result));
        Assert.Equal(0, reservations.Locks);
        AssertCounted(outcome, "client");
    }

    [Fact]
    public async Task An_unknown_time_zone_is_reported()
    {
        contract.TimeZoneId = "Not/AZone";

        var result = await Reschedule(At(14));

        Assert.Equal("booking.business.unknown_time_zone", Code(result));
        AssertCounted("unknown_time_zone", "client");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("tomorrow")]
    [InlineData("2030-05-06T14:00:00")]
    public async Task A_missing_or_malformed_start_is_invalid(string? startsAt)
    {
        var result = await Reschedule(startsAt);

        Assert.Equal("booking.validation.invalid_starts_at", Code(result));
        AssertCounted("invalid_starts_at", null);
    }

    [Fact]
    public async Task An_empty_professional_id_is_invalid()
    {
        var result = await Reschedule(At(14), Guid.Empty);

        Assert.Equal("booking.validation.invalid_request", Code(result));
        AssertCounted("invalid_request", null);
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

    private sealed class RunTwiceTransactions : IBookingTransactions
    {
        public async Task<Result<T>> ExecuteAsync<T>(
            Func<CancellationToken, Task<Result<T>>> work,
            Func<T, CancellationToken, Task<bool>>? verifySucceeded,
            CancellationToken cancellationToken)
        {
            await work(cancellationToken);
            return await work(cancellationToken);
        }
    }

    private sealed class FakeUnitOfWork : IBookingUnitOfWork
    {
        public int Saves { get; private set; }

        public BookingException? Failure { get; set; }

        public Task<Result> SaveChangesAsync(CancellationToken cancellationToken)
        {
            Saves++;
            return Task.FromResult(Failure is null ? Result.Success() : Result.Error(Failure));
        }
    }

    private sealed class FakeOwnership : IBusinessOwnership
    {
        public HashSet<(Guid Business, Guid User)> Owners { get; } = [];

        public Task<bool> IsOwnerOfAsync(Guid businessId, Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(Owners.Contains((businessId, userId)));
    }

    private sealed class FakeContract : ISchedulingReadContract
    {
        public SchedulingReadStatus Status { get; set; } = SchedulingReadStatus.Found;

        public string TimeZoneId { get; set; } = "UTC";

        public int ServiceDuration { get; set; } = 60;

        public DayOffRange[] DaysOff { get; set; } = [];

        public int Calls { get; private set; }

        public Task<SchedulingReadResult> GetSchedulingDataAsync(SchedulingQuery query, CancellationToken cancellationToken)
        {
            Calls++;
            if (Status != SchedulingReadStatus.Found)
            {
                return Task.FromResult(SchedulingReadResult.Failed(Status));
            }

            CatalogWorkingInterval[] hours = [new(DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(17, 0))];
            return Task.FromResult(SchedulingReadResult.Found(new SchedulingData(
                TimeZoneId,
                new ServiceSnapshot(ServiceId, "Cut", ServiceDuration, 5000, "BRL", true),
                [new ProfessionalSchedule(Ana, hours, DaysOff), new ProfessionalSchedule(Bia, hours, DaysOff)])));
        }
    }

    private sealed class FakeReservations : IReservationRepository
    {
        public List<Reservation> Stored { get; } = [];

        public int Locks { get; private set; }

        public bool HideFromLock { get; set; }

        public Guid? LastExcludedId { get; private set; }

        public void Add(Reservation reservation) => throw new NotSupportedException();

        public Task<Reservation?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Stored.FirstOrDefault(reservation => reservation.Id == id));

        public Task<Reservation?> GetForUpdateAsync(Guid id, CancellationToken cancellationToken)
        {
            Locks++;
            return HideFromLock ? Task.FromResult<Reservation?>(null) : Task.FromResult(Stored.FirstOrDefault(reservation => reservation.Id == id));
        }

        public Task<bool> HasActiveOverlapAsync(Guid professionalId, DateTimeOffset start, DateTimeOffset end, Guid? excludingBookingId, CancellationToken cancellationToken)
        {
            LastExcludedId = excludingBookingId;
            return Task.FromResult(Stored.Any(reservation =>
                reservation.Id != excludingBookingId
                && reservation.ProfessionalId == professionalId
                && reservation.Status == ReservationStatus.Confirmed
                && reservation.StartsAt < end
                && reservation.EndsAt > start));
        }

        public Task<IReadOnlyList<Reservation>> ListByBusinessAsync(Guid businessId, Guid? professionalId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Reservation>> ListByClientAsync(Guid clientId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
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
