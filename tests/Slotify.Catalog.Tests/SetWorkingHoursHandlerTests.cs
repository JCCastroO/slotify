using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using OperationResult;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class SetWorkingHoursHandlerTests
{
    private static readonly Guid OwnerId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private readonly Business business = Business.Register(OwnerId, "Acme", "UTC").TryGetValue(out var created)
        ? created
        : throw new InvalidOperationException();

    private readonly Professional professional;
    private readonly List<string> calls = [];
    private readonly FakeSchedules schedules;
    private readonly FakeTransactions transactions;
    private readonly FakeUnitOfWork unitOfWork;
    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
    private readonly MetricCollector<long> counter;

    public SetWorkingHoursHandlerTests()
    {
        professional = Professional.Register(business.Id, "Ana").TryGetValue(out var value)
            ? value
            : throw new InvalidOperationException();
        schedules = new FakeSchedules(calls);
        transactions = new FakeTransactions(calls);
        unitOfWork = new FakeUnitOfWork(calls);
        counter = new MetricCollector<long>(meterFactory, CatalogMetrics.MeterName, CatalogMetrics.WorkingHoursSetName);
    }

    private static IReadOnlyList<DayInput> ValidWeek() =>
    [
        new(1, [new IntervalInput("09:00", "12:00"), new IntervalInput("13:00", "18:00")]),
        new(7, [new IntervalInput("10:00", "14:00")]),
    ];

    private Task<Result<WeeklySchedule>> Set(IReadOnlyList<DayInput>? days, Guid? ownerId = null, Guid? businessId = null, Guid? professionalId = null) =>
        new SetWorkingHoursHandler(
            new FakeBusinesses(business),
            new FakeProfessionals(business, professional, calls),
            schedules,
            unitOfWork,
            transactions,
            new CatalogMetrics(meterFactory),
            NullLogger<SetWorkingHoursHandler>.Instance)
            .Handle(new SetWorkingHours(ownerId ?? OwnerId, businessId ?? business.Id, professionalId ?? professional.Id, days), default);

    private void AssertCounted(string outcome)
    {
        var measurement = Assert.Single(counter.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        var tag = Assert.Single(measurement.Tags);
        Assert.Equal("outcome", tag.Key);
        Assert.Equal(outcome, tag.Value);
    }

    [Fact]
    public async Task A_valid_week_locks_then_replaces_then_saves_then_commits_and_counts_success()
    {
        var result = await Set(ValidWeek());

        Assert.True(result.IsSuccess);
        Assert.Equal(["begin", "lock-professional", "replace", "save", "commit"], calls);
        Assert.Equal(3, schedules.Replaced!.Intervals.Count);
        Assert.True(result.TryGetValue(out var returned));
        Assert.Same(schedules.Replaced, returned);
        AssertCounted("success");
    }

    [Fact]
    public async Task An_empty_week_is_replaced_to_clear_the_schedule()
    {
        var result = await Set([]);

        Assert.True(result.IsSuccess);
        Assert.Empty(schedules.Replaced!.Intervals);
    }

    [Fact]
    public async Task A_foreign_owner_gets_business_not_found_without_locking_or_writing()
    {
        var result = await Set(ValidWeek(), ownerId: Guid.NewGuid());

        Assert.Same(CatalogErrors.BusinessNotFound, result.Exception);
        Assert.DoesNotContain("lock-professional", calls);
        Assert.DoesNotContain("replace", calls);
        AssertCounted("not_found");
    }

    [Fact]
    public async Task An_unknown_business_gets_business_not_found()
    {
        var result = await Set(ValidWeek(), businessId: Guid.NewGuid());

        Assert.Same(CatalogErrors.BusinessNotFound, result.Exception);
        AssertCounted("not_found");
    }

    [Fact]
    public async Task An_unknown_professional_gets_professional_not_found_without_writing()
    {
        var result = await Set(ValidWeek(), professionalId: Guid.NewGuid());

        Assert.Same(CatalogErrors.ProfessionalNotFound, result.Exception);
        Assert.DoesNotContain("replace", calls);
        Assert.DoesNotContain("save", calls);
        AssertCounted("not_found");
    }

    [Fact]
    public async Task An_invalid_week_writes_nothing_rolls_back_and_counts_invalid()
    {
        var result = await Set([new DayInput(1, [new IntervalInput("09:00", "09:03")])]);

        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal("catalog.validation.invalid_interval", error.Code);
        Assert.Equal(["begin", "lock-professional", "rollback"], calls);
        Assert.Null(schedules.Replaced);
        AssertCounted("invalid");
    }

    [Fact]
    public async Task An_overlapping_week_writes_nothing_and_counts_invalid()
    {
        var result = await Set([new DayInput(2, [new IntervalInput("09:00", "12:00"), new IntervalInput("11:00", "13:00")])]);

        Assert.Equal("catalog.validation.intervals_overlap", Assert.IsType<CatalogException>(result.Exception).Code);
        Assert.Null(schedules.Replaced);
        AssertCounted("invalid");
    }

    [Fact]
    public async Task A_failed_save_rolls_back_and_returns_the_error()
    {
        unitOfWork.Outcome = Result.Error(CatalogErrors.ProfessionalNotFound);

        var result = await Set(ValidWeek());

        Assert.False(result.IsSuccess);
        Assert.Equal("rollback", calls[^1]);
    }

    [Fact]
    public async Task A_retried_transaction_replaces_the_week_again_and_counts_once()
    {
        transactions.Attempts = 2;

        var result = await Set(ValidWeek());

        Assert.True(result.IsSuccess);
        Assert.Equal(2, calls.Count(call => call == "lock-professional"));
        AssertCounted("success");
    }

    private sealed class FakeTransactions(List<string> calls) : ICatalogTransactions
    {
        public int Attempts { get; set; } = 1;

        public async Task<Result<T>> ExecuteAsync<T>(
            Func<CancellationToken, Task<Result<T>>> work,
            Func<T, CancellationToken, Task<bool>>? verifySucceeded,
            CancellationToken cancellationToken)
        {
            for (var attempt = 1; ; attempt++)
            {
                calls.Add("begin");
                var result = await work(cancellationToken);
                if (!result.IsSuccess || attempt < Attempts)
                {
                    calls.Add("rollback");
                    if (!result.IsSuccess)
                    {
                        return result;
                    }

                    continue;
                }

                calls.Add("commit");
                return result;
            }
        }
    }

    private sealed class FakeBusinesses(Business business) : IBusinessRepository
    {
        public void Add(Business item) => throw new NotSupportedException();

        public Task<Business?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult<Business?>(business.Id == id ? business : null);

        public Task<Business?> GetOwnedForUpdateAsync(Guid id, Guid ownerId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeProfessionals(Business business, Professional professional, List<string> calls) : IProfessionalRepository
    {
        public void Add(Professional item) => throw new NotSupportedException();

        public Task<Professional?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Professional?> GetForUpdateAsync(Guid businessId, Guid professionalId, CancellationToken cancellationToken)
        {
            calls.Add("lock-professional");
            return Task.FromResult<Professional?>(
                businessId == business.Id && professionalId == professional.Id ? professional : null);
        }

        public Task<IReadOnlyList<Professional>> ListByBusinessAsync(Guid businessId, bool? isActive, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<int> CountActiveByBusinessAsync(Guid businessId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeSchedules(List<string> calls) : IWeeklyScheduleRepository
    {
        public WeeklySchedule? Replaced { get; private set; }

        public Task<WeeklySchedule> GetAsync(Guid businessId, Guid professionalId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task ReplaceAsync(WeeklySchedule schedule, CancellationToken cancellationToken)
        {
            calls.Add("replace");
            Replaced = schedule;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeUnitOfWork(List<string> calls) : ICatalogUnitOfWork
    {
        public Result Outcome { get; set; } = Result.Success();

        public Task<Result> SaveChangesAsync(CancellationToken cancellationToken)
        {
            calls.Add("save");
            return Task.FromResult(Outcome);
        }
    }
}
