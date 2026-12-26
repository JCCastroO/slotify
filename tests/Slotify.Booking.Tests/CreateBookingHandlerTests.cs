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

public class CreateBookingHandlerTests
{
    private static readonly Guid BusinessId = Guid.NewGuid();
    private static readonly Guid ServiceId = Guid.NewGuid();
    private static readonly Guid ClientId = Guid.NewGuid();
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2030, 5, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
    private readonly MetricCollector<long> counter;
    private readonly FakeContract contract = new();
    private readonly FakeReservations reservations = new();
    private readonly FakeTransactions transactions;
    private readonly FakeIdempotencyKeys idempotencyKeys = new();
    private readonly TestClock clock = new(Now);

    public CreateBookingHandlerTests()
    {
        counter = new MetricCollector<long>(meterFactory, BookingMetrics.MeterName, BookingMetrics.BookingsCreatedName);
        transactions = new FakeTransactions();
        contract.Result = SchedulingReadResult.Found(Data());
    }

    private static SchedulingData Data(int price = 5000, string zone = "UTC") =>
        new(
            zone,
            new ServiceSnapshot(ServiceId, "Haircut", 60, price, "BRL", true),
            [new ProfessionalSchedule(Ana, [new CatalogWorkingInterval(DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(17, 0))], [])]);

    private static DateTimeOffset At(int hour, int minute = 0) => new(2030, 5, 6, hour, minute, 0, TimeSpan.Zero);

    private Task<Result<CreatedBooking>> Book(string? startsAt = "2030-05-06T10:00:00Z", Guid? clientId = null, Guid? professionalId = null, string? key = "key-1") =>
        new CreateBookingHandler(
            contract,
            reservations,
            transactions,
            idempotencyKeys,
            reservations,
            clock,
            new BookingMetrics(meterFactory),
            NullLogger<CreateBookingHandler>.Instance)
            .Handle(new CreateBooking(BusinessId, clientId ?? ClientId, ServiceId, professionalId ?? Ana, startsAt, key), default);

    private void AssertCounted(string outcome, string? status = null)
    {
        var measurement = Assert.Single(counter.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        var tags = measurement.Tags.ToDictionary(tag => tag.Key, tag => tag.Value);
        Assert.Equal(outcome, tags["outcome"]);
        Assert.Equal(status, tags.GetValueOrDefault("status"));
        Assert.Equal(status is null ? 1 : 2, tags.Count);
    }

    private static BookingException Error(Result<CreatedBooking> result)
    {
        Assert.False(result.IsSuccess);
        return Assert.IsType<BookingException>(result.Exception);
    }

    [Fact]
    public async Task A_priced_service_is_stored_as_pending_expiring_fifteen_minutes_after_now_for_the_client_with_a_copy_of_the_service()
    {
        var result = await Book();

        Assert.True(result.TryGetValue(out var created));
        var stored = Assert.Single(reservations.Stored);
        Assert.Equal(created.Id, stored.Id);
        Assert.Equal(ClientId, stored.ClientId);
        Assert.Equal(ReservationStatus.Pending, stored.Status);
        Assert.Equal(Now.AddMinutes(15), stored.ExpiresAt);
        Assert.Equal(At(10), stored.StartsAt);
        Assert.Equal(At(11), stored.EndsAt);
        Assert.Equal(("Haircut", 60, 5000, "BRL"), (stored.ServiceName, stored.DurationMinutes, stored.PriceInCents, stored.Currency));
        Assert.Equal("pending", created.Status);
        Assert.Equal(Now.AddMinutes(15), created.ExpiresAt);
        AssertCounted("success", "pending");
    }

    [Fact]
    public async Task A_free_service_is_stored_as_confirmed_without_an_expiry()
    {
        contract.Result = SchedulingReadResult.Found(Data(price: 0));

        var result = await Book();

        Assert.True(result.TryGetValue(out var created));
        var stored = Assert.Single(reservations.Stored);
        Assert.Equal(ReservationStatus.Confirmed, stored.Status);
        Assert.Null(stored.ExpiresAt);
        Assert.Equal("confirmed", created.Status);
        Assert.Null(created.ExpiresAt);
        AssertCounted("success", "confirmed");
    }

    [Fact]
    public async Task The_catalog_is_asked_once_about_the_professional_and_service_with_a_three_day_window()
    {
        await Book();

        Assert.Equal(1, contract.Calls);
        Assert.Equal(new SchedulingQuery(BusinessId, ServiceId, Ana, new DateOnly(2030, 5, 5), new DateOnly(2030, 5, 7)), contract.LastQuery);
    }

    [Fact]
    public async Task A_non_utc_offset_is_converted_to_the_same_instant()
    {
        var result = await Book("2030-05-06T07:00:00-03:00");

        Assert.True(result.IsSuccess);
        Assert.Equal(At(10), Assert.Single(reservations.Stored).StartsAt);
    }

    [Fact]
    public async Task The_offered_check_uses_the_business_local_date()
    {
        contract.Result = SchedulingReadResult.Found(Data(zone: "America/Sao_Paulo"));

        var result = await Book("2030-05-06T10:00:00-03:00");

        Assert.True(result.IsSuccess);
        Assert.Equal(At(13), Assert.Single(reservations.Stored).StartsAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2030-05-06T10:00:00")]
    [InlineData("2030-05-06")]
    [InlineData("2030-05-06 10:00:00Z")]
    [InlineData("not-a-date")]
    [InlineData("2030-05-06T10:00:00+0300")]
    public async Task A_start_time_without_an_offset_or_malformed_is_a_validation_error_and_never_reads_the_catalog(string? startsAt)
    {
        var result = await Book(startsAt);

        var error = Error(result);
        Assert.Equal("booking.validation.invalid_starts_at", error.Code);
        Assert.Equal("validation", error.Category);
        Assert.Equal(0, contract.Calls);
        Assert.Empty(reservations.Stored);
        AssertCounted("invalid_starts_at");
    }

    [Fact]
    public async Task An_empty_id_is_a_validation_error()
    {
        var result = await Book(professionalId: Guid.Empty);

        Assert.Equal("booking.validation.invalid_request", Error(result).Code);
        Assert.Equal(0, contract.Calls);
        AssertCounted("invalid_request");
    }

    [Theory]
    [InlineData(SchedulingReadStatus.BusinessNotFound, "booking.not_found.business", "business_not_found")]
    [InlineData(SchedulingReadStatus.ServiceNotFound, "booking.not_found.service", "service_not_found")]
    [InlineData(SchedulingReadStatus.ProfessionalNotFound, "booking.not_found.professional", "professional_not_found")]
    [InlineData(SchedulingReadStatus.ServiceInactive, "booking.conflict.item_inactive", "item_inactive")]
    [InlineData(SchedulingReadStatus.ProfessionalInactive, "booking.conflict.item_inactive", "item_inactive")]
    [InlineData(SchedulingReadStatus.ProfessionalDoesNotOfferService, "booking.business.service_not_offered", "service_not_offered")]
    public async Task Each_catalog_failure_maps_to_its_own_error_and_outcome(SchedulingReadStatus status, string code, string outcome)
    {
        contract.Result = SchedulingReadResult.Failed(status);

        var result = await Book();

        Assert.Equal(code, Error(result).Code);
        Assert.Empty(reservations.Stored);
        AssertCounted(outcome);
    }

    [Fact]
    public async Task An_invalid_range_from_the_catalog_is_a_bug_not_a_client_error()
    {
        contract.Result = SchedulingReadResult.Failed(SchedulingReadStatus.InvalidRange);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Book());
    }

    [Theory]
    [InlineData("2030-05-06T10:10:00Z")]
    [InlineData("2030-05-06T08:45:00Z")]
    [InlineData("2030-05-06T16:15:00Z")]
    [InlineData("2030-05-07T10:00:00Z")]
    [InlineData("2030-04-30T10:00:00Z")]
    [InlineData("2030-05-06T10:00:30Z")]
    [InlineData("2031-05-06T10:00:00Z")]
    public async Task A_time_the_calculator_would_not_offer_is_slot_not_offered(string startsAt)
    {
        var result = await Book(startsAt);

        var error = Error(result);
        Assert.Equal("booking.business.slot_not_offered", error.Code);
        Assert.Equal("business", error.Category);
        Assert.Empty(reservations.Stored);
        AssertCounted("slot_not_offered");
    }

    [Fact]
    public async Task The_last_slot_that_fits_is_offered_and_one_step_later_is_not()
    {
        Assert.True((await Book("2030-05-06T16:00:00Z")).IsSuccess);
        Assert.Equal("booking.business.slot_not_offered", Error(await Book("2030-05-06T16:15:00Z")).Code);
    }

    [Fact]
    public async Task A_day_off_is_slot_not_offered()
    {
        var day = new DateOnly(2030, 5, 6);
        var data = Data();
        contract.Result = SchedulingReadResult.Found(data with
        {
            Professionals = [data.Professionals[0] with { DaysOff = [new DayOffRange(day, day)] }],
        });

        Assert.Equal("booking.business.slot_not_offered", Error(await Book()).Code);
    }

    [Fact]
    public async Task A_time_in_the_past_is_slot_not_offered()
    {
        clock.Now = At(10);

        Assert.Equal("booking.business.slot_not_offered", Error(await Book()).Code);
    }

    [Fact]
    public async Task Unknown_time_zone_is_a_business_error()
    {
        contract.Result = SchedulingReadResult.Found(Data(zone: "Mars/Olympus_Mons"));

        var result = await Book();

        Assert.Equal("booking.business.unknown_time_zone", Error(result).Code);
        AssertCounted("unknown_time_zone");
    }

    [Fact]
    public async Task A_partial_overlap_is_slot_taken_and_nothing_is_stored()
    {
        reservations.Stored.Add(Existing(At(10), At(11)));

        var result = await Book("2030-05-06T10:45:00Z");

        var error = Error(result);
        Assert.Equal("booking.conflict.slot_taken", error.Code);
        Assert.Equal("conflict", error.Category);
        Assert.Single(reservations.Stored);
        AssertCounted("slot_taken");
    }

    [Fact]
    public async Task A_booking_that_starts_exactly_when_another_ends_succeeds()
    {
        reservations.Stored.Add(Existing(At(10), At(11)));

        var result = await Book("2030-05-06T11:00:00Z");

        Assert.True(result.IsSuccess);
        Assert.Equal(2, reservations.Stored.Count);
    }

    [Fact]
    public async Task A_booking_that_ends_exactly_when_another_starts_succeeds()
    {
        reservations.Stored.Add(Existing(At(11), At(12)));

        Assert.True((await Book("2030-05-06T10:00:00Z")).IsSuccess);
    }

    [Fact]
    public async Task A_cancelled_booking_does_not_block()
    {
        var cancelled = Existing(At(10), At(11));
        cancelled.Cancel(ClientId, BookingActor.Owner, Now);
        reservations.Stored.Add(cancelled);

        Assert.True((await Book()).IsSuccess);
    }

    [Fact]
    public async Task Another_professionals_booking_does_not_block()
    {
        reservations.Stored.Add(Existing(At(10), At(11), Guid.NewGuid()));

        Assert.True((await Book()).IsSuccess);
    }

    [Fact]
    public async Task The_work_runs_once_inside_the_transaction_and_the_idempotency_key_is_saved_with_the_response()
    {
        var result = await Book();

        Assert.True(result.TryGetValue(out var created));
        Assert.Equal(1, contract.Calls);
        Assert.Equal(1, transactions.Executions);
        Assert.False(transactions.HasVerification);
        Assert.Single(reservations.Stored);
        Assert.Equal(created, idempotencyKeys.Responses["key-1"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("tab\tkey")]
    [InlineData("caf\u00e9")]
    [InlineData("\u007f")]
    public async Task An_invalid_or_missing_key_is_a_validation_error_and_nothing_else_runs(string? key)
    {
        var result = await Book(key: key);

        Assert.Equal("booking.validation.idempotency_key_required", Error(result).Code);
        Assert.Equal(0, contract.Calls);
        Assert.Equal(0, transactions.Executions);
        AssertCounted("idempotency_key_required");
    }

    [Fact]
    public async Task A_key_of_100_visible_ascii_characters_is_accepted_and_101_is_rejected()
    {
        Assert.True((await Book(key: new string('~', 100))).IsSuccess);
        counter.Clear();

        var result = await Book(key: new string('~', 101));

        Assert.Equal("booking.validation.idempotency_key_required", Error(result).Code);
        AssertCounted("idempotency_key_required");
    }

    [Fact]
    public async Task A_save_failure_inside_the_transaction_is_returned_and_counted()
    {
        reservations.SaveResult = Result.Error(BookingErrors.SlotTaken);

        var result = await Book();

        Assert.Equal("booking.conflict.slot_taken", Error(result).Code);
        AssertCounted("constraint_rejected");
    }

    [Fact]
    public async Task The_professional_is_locked_once_before_the_insert()
    {
        await Book();

        Assert.Equal([$"lock:{Ana}", "add", "save"], reservations.Calls);
    }

    [Fact]
    public async Task A_fast_path_conflict_never_takes_the_lock_or_inserts()
    {
        reservations.Stored.Add(Existing(At(10), At(11)));

        await Book();

        Assert.Empty(reservations.Calls);
    }

    private static Reservation Existing(DateTimeOffset start, DateTimeOffset end, Guid? professionalId = null) =>
        Reservation.Create(
            BusinessId,
            professionalId ?? Ana,
            ServiceId,
            Guid.NewGuid(),
            start,
            new BookedService("Other", (int)(end - start).TotalMinutes, 1000, "BRL"),
            Now);

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeContract : ISchedulingReadContract
    {
        public SchedulingReadResult Result { get; set; } = SchedulingReadResult.Failed(SchedulingReadStatus.ServiceNotFound);

        public SchedulingQuery? LastQuery { get; private set; }

        public int Calls { get; private set; }

        public Task<SchedulingReadResult> GetSchedulingDataAsync(SchedulingQuery query, CancellationToken cancellationToken)
        {
            Calls++;
            LastQuery = query;
            return Task.FromResult(Result);
        }
    }

    private sealed class FakeReservations : IReservationRepository, IBookingUnitOfWork
    {
        public List<Reservation> Stored { get; } = [];

        public Result SaveResult { get; set; } = Result.Success();

        private readonly List<Reservation> pending = [];

        public List<string> Calls { get; } = [];

        public void Add(Reservation reservation)
        {
            Calls.Add("add");
            pending.Add(reservation);
        }

        public Task<Result> SaveChangesAsync(CancellationToken cancellationToken)
        {
            Calls.Add("save");
            if (SaveResult.IsSuccess)
            {
                Stored.AddRange(pending);
            }

            pending.Clear();
            return Task.FromResult(SaveResult);
        }

        public Task<IReadOnlyList<Reservation>> ListByBusinessAsync(Guid businessId, Guid? professionalId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Reservation?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Stored.FirstOrDefault(reservation => reservation.Id == id));

        public Task<IReadOnlyList<Reservation>> ListByClientAsync(Guid clientId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Reservation?> GetForUpdateAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> HasActiveOverlapAsync(Guid professionalId, DateTimeOffset start, DateTimeOffset end, Guid? excludingBookingId, CancellationToken cancellationToken) =>
            Task.FromResult(Stored.Any(reservation =>
                reservation.ProfessionalId == professionalId
                && ReservationStatuses.Active.Contains(reservation.Status)
                && reservation.StartsAt < end
                && reservation.EndsAt > start));

        public Task<int> ExpireOverduePendingAsync(Guid professionalId, DateTimeOffset start, DateTimeOffset end, Guid? excludingBookingId, DateTimeOffset now, CancellationToken cancellationToken) =>
            Task.FromResult(0);

        public Task<int> ExpireAllOverduePendingAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task LockProfessionalAsync(Guid professionalId, CancellationToken cancellationToken)
        {
            Calls.Add($"lock:{professionalId}");
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<BusyPeriod>> ListBusyPeriodsAsync(
            IReadOnlyCollection<Guid> professionalIds,
            DateTimeOffset from,
            DateTimeOffset to, DateTimeOffset now,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeIdempotencyKeys : IIdempotencyKeys
    {
        private readonly Dictionary<string, byte[]> hashes = [];

        public Dictionary<string, CreatedBooking> Responses { get; } = [];

        public Task<bool> TryInsertAsync(Guid clientId, string key, byte[] requestHash, CancellationToken cancellationToken) =>
            Task.FromResult(hashes.TryAdd(key, requestHash));

        public Task<IdempotencyEntry?> GetAsync(Guid clientId, string key, CancellationToken cancellationToken) =>
            Task.FromResult<IdempotencyEntry?>(hashes.TryGetValue(key, out var hash)
                ? new IdempotencyEntry(hash, Responses.GetValueOrDefault(key))
                : null);

        public Task<int> DeleteCreatedBeforeAsync(DateTimeOffset cutoff, int batchSize, CancellationToken cancellationToken) => Task.FromResult(0);

        public Task SaveResponseAsync(Guid clientId, string key, CreatedBooking response, CancellationToken cancellationToken)
        {
            Responses[key] = response;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeTransactions : IBookingTransactions
    {
        private bool verifies;

        public int Executions { get; private set; }

        public bool HasVerification => verifies;

        public Task<Result<T>> ExecuteAsync<T>(
            Func<CancellationToken, Task<Result<T>>> work,
            Func<T, CancellationToken, Task<bool>>? verifySucceeded,
            CancellationToken cancellationToken)
        {
            Executions++;
            verifies = verifySucceeded is not null;
            return work(cancellationToken);
        }
    }
}
