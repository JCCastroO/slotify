using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OperationResult;
using Slotify.Booking.Application;
using Slotify.Booking.Domain;
using Slotify.Catalog.Contracts;
using CatalogWorkingInterval = Slotify.Catalog.Contracts.WorkingInterval;

namespace Slotify.Booking.Tests;

public class GetAvailableSlotsHandlerTests
{
    private static readonly Guid BusinessId = Guid.NewGuid();
    private static readonly Guid ServiceId = Guid.NewGuid();
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly Guid Bia = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2030, 5, 1, 12, 0, 0, TimeSpan.Zero);
    private const string Monday = "2030-05-06";

    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
    private readonly MetricCollector<long> counter;
    private readonly FakeContract contract = new();
    private readonly FakeReservations reservations = new();
    private readonly TestClock clock = new(Now);
    private readonly CapturingLogger logger = new();

    public GetAvailableSlotsHandlerTests()
    {
        counter = new MetricCollector<long>(meterFactory, BookingMetrics.MeterName, BookingMetrics.SlotSearchesName);
        contract.Result = SchedulingReadResult.Found(Data(Schedule(Ana)));
    }

    private static SchedulingData Data(params ProfessionalSchedule[] professionals) =>
        new("UTC", new ServiceSnapshot(ServiceId, "Haircut", 60, 5000, "BRL", true), professionals);

    private static ProfessionalSchedule Schedule(Guid id, params DayOffRange[] daysOff) =>
        new(id, [new CatalogWorkingInterval(DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(11, 0))], daysOff);

    private static DateTimeOffset At(int hour, int minute = 0) => new(2030, 5, 6, hour, minute, 0, TimeSpan.Zero);

    private Task<Result<AvailableSlots>> Search(string? date = Monday, Guid? professionalId = null) =>
        new GetAvailableSlotsHandler(contract, reservations, clock, new BookingMetrics(meterFactory), logger)
            .Handle(new GetAvailableSlots(BusinessId, ServiceId, professionalId, date), default);

    private void AssertCounted(string outcome)
    {
        var measurement = Assert.Single(counter.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        var tag = Assert.Single(measurement.Tags);
        Assert.Equal("outcome", tag.Key);
        Assert.Equal(outcome, tag.Value);
    }

    private static IReadOnlyList<DateTimeOffset> Starts(Result<AvailableSlots> result) =>
        result.TryGetValue(out var value) ? value.Slots.Select(slot => slot.StartsAt).ToArray() : throw new InvalidOperationException();

    [Fact]
    public async Task Free_day_returns_the_grid_slots_and_counts_success()
    {
        var result = await Search();

        Assert.Equal([At(9), At(9, 15), At(9, 30), At(9, 45), At(10)], Starts(result));
        AssertCounted("success");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2030-02-30")]
    [InlineData("06/05/2030")]
    [InlineData("2030-5-6")]
    [InlineData("not-a-date")]
    public async Task Invalid_date_is_a_validation_error_and_never_reads_the_catalog(string? date)
    {
        var result = await Search(date);

        var error = Errors(result);
        Assert.Equal("booking.validation.invalid_date", error.Code);
        Assert.Equal(0, contract.Calls);
        AssertCounted("invalid_date");
    }

    [Theory]
    [InlineData(SchedulingReadStatus.BusinessNotFound)]
    [InlineData(SchedulingReadStatus.ServiceNotFound)]
    [InlineData(SchedulingReadStatus.ServiceInactive)]
    public async Task Unknown_or_inactive_service_is_not_found(SchedulingReadStatus status)
    {
        contract.Result = SchedulingReadResult.Failed(status);

        var result = await Search();

        Assert.Equal("booking.not_found.service", Errors(result).Code);
        AssertCounted("service_not_found");
    }

    [Theory]
    [InlineData(SchedulingReadStatus.ProfessionalNotFound)]
    [InlineData(SchedulingReadStatus.ProfessionalInactive)]
    [InlineData(SchedulingReadStatus.ProfessionalDoesNotOfferService)]
    public async Task Unknown_or_inactive_professional_is_not_found(SchedulingReadStatus status)
    {
        contract.Result = SchedulingReadResult.Failed(status);

        var result = await Search(professionalId: Ana);

        Assert.Equal("booking.not_found.professional", Errors(result).Code);
        AssertCounted("professional_not_found");
    }

    [Fact]
    public async Task A_booked_slot_disappears()
    {
        reservations.Busy.Add(new BusyPeriod(Ana, At(9), At(10)));

        var result = await Search();

        Assert.Equal([At(10)], Starts(result));
    }

    [Fact]
    public async Task Busy_periods_of_one_professional_do_not_block_another()
    {
        contract.Result = SchedulingReadResult.Found(Data(Schedule(Ana), Schedule(Bia)));
        reservations.Busy.Add(new BusyPeriod(Ana, At(9), At(11)));

        var result = await Search();

        Assert.True(result.TryGetValue(out var value));
        Assert.All(value.Slots, slot => Assert.Equal(Bia, slot.ProfessionalId));
        Assert.Equal(5, value.Slots.Count);
        Assert.Equal(new[] { Ana, Bia }.Order(), reservations.RequestedProfessionals.Order());
    }

    [Fact]
    public async Task Professional_filter_is_passed_to_the_catalog_and_only_that_professional_is_returned()
    {
        contract.Result = SchedulingReadResult.Found(Data(Schedule(Bia)));

        var result = await Search(professionalId: Bia);

        Assert.Equal(Bia, contract.LastQuery!.ProfessionalId);
        Assert.Equal(BusinessId, contract.LastQuery.BusinessId);
        Assert.Equal(ServiceId, contract.LastQuery.ServiceId);
        Assert.Equal(new DateOnly(2030, 5, 6), contract.LastQuery.From);
        Assert.Equal(contract.LastQuery.From, contract.LastQuery.To);
        Assert.True(result.TryGetValue(out var value));
        Assert.All(value.Slots, slot => Assert.Equal(Bia, slot.ProfessionalId));
        Assert.Equal([Bia], reservations.RequestedProfessionals);
    }

    [Fact]
    public async Task Without_a_filter_the_catalog_is_asked_for_every_professional()
    {
        await Search();

        Assert.Null(contract.LastQuery!.ProfessionalId);
    }

    [Fact]
    public async Task Day_off_removes_the_professionals_slots()
    {
        var day = new DateOnly(2030, 5, 6);
        contract.Result = SchedulingReadResult.Found(Data(Schedule(Ana, new DayOffRange(day, day))));

        var result = await Search();

        Assert.Empty(Starts(result));
        AssertCounted("success");
    }

    [Fact]
    public async Task The_injected_clock_decides_which_slots_are_in_the_past()
    {
        clock.Now = At(9, 30);

        var result = await Search();

        Assert.Equal([At(9, 45), At(10)], Starts(result));
    }

    [Fact]
    public async Task A_past_date_returns_no_slots()
    {
        clock.Now = new DateTimeOffset(2030, 5, 7, 0, 0, 0, TimeSpan.Zero);

        var result = await Search();

        Assert.Empty(Starts(result));
    }

    [Fact]
    public async Task Unknown_time_zone_fails_logs_the_code_and_counts_it()
    {
        contract.Result = SchedulingReadResult.Found(Data(Schedule(Ana)) with { TimeZoneId = "Mars/Olympus_Mons" });

        var result = await Search();

        Assert.Equal("booking.slots.unknown_time_zone", Errors(result).Code);
        AssertCounted("unknown_time_zone");
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains("booking.slots.unknown_time_zone"));
        Assert.DoesNotContain(logger.Entries, entry => entry.Message.Contains("Mars"));
    }

    [Fact]
    public async Task Busy_range_covers_the_whole_local_day_in_any_zone()
    {
        await Search();

        Assert.True(reservations.From <= new DateTimeOffset(2030, 5, 5, 14, 0, 0, TimeSpan.Zero));
        Assert.True(reservations.To >= new DateTimeOffset(2030, 5, 7, 10, 0, 0, TimeSpan.Zero));
    }

    private static BookingException Errors(Result<AvailableSlots> result)
    {
        Assert.False(result.IsSuccess);
        return Assert.IsType<BookingException>(result.Exception);
    }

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

    private sealed class FakeReservations : IReservationRepository
    {
        public List<BusyPeriod> Busy { get; } = [];

        public IReadOnlyCollection<Guid> RequestedProfessionals { get; private set; } = [];

        public DateTimeOffset From { get; private set; }

        public DateTimeOffset To { get; private set; }

        public void Add(Reservation reservation) => throw new NotSupportedException();

        public Task<IReadOnlyList<Reservation>> ListByBusinessAsync(Guid businessId, Guid? professionalId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Reservation?> GetByIdAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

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
            CancellationToken cancellationToken)
        {
            RequestedProfessionals = professionalIds;
            From = from;
            To = to;
            return Task.FromResult<IReadOnlyList<BusyPeriod>>(
                Busy.Where(busy => professionalIds.Contains(busy.ProfessionalId) && busy.Start < to && busy.End > from).ToArray());
        }
    }

    private sealed class CapturingLogger : ILogger<GetAvailableSlotsHandler>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => NullLogger.Instance.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
