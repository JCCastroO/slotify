using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using OperationResult;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class GetWorkingHoursHandlerTests
{
    private static readonly Guid OwnerId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private readonly Business business = Business.Register(OwnerId, "Acme", "UTC").TryGetValue(out var created)
        ? created
        : throw new InvalidOperationException();

    private readonly Professional professional;
    private readonly Professional foreignProfessional;
    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
    private readonly MetricCollector<long> counter;
    private readonly WeeklySchedule stored;

    public GetWorkingHoursHandlerTests()
    {
        professional = Professional.Register(business.Id, "Ana").TryGetValue(out var value)
            ? value
            : throw new InvalidOperationException();
        foreignProfessional = Professional.Register(Guid.NewGuid(), "Bia").TryGetValue(out var other)
            ? other
            : throw new InvalidOperationException();
        stored = new WeeklySchedule(business.Id, professional.Id);
        Assert.True(stored.Replace([new DayInput(1, [new IntervalInput("09:00", "12:00")])]).IsSuccess);
        counter = new MetricCollector<long>(meterFactory, CatalogMetrics.MeterName, CatalogMetrics.WorkingHoursReadsName);
    }

    private Task<Result<WeeklySchedule>> Get(Guid? ownerId = null, Guid? businessId = null, Guid? professionalId = null, WeeklySchedule? schedule = null) =>
        new GetWorkingHoursHandler(
            new FakeBusinesses(business),
            new FakeProfessionals(professional, foreignProfessional),
            new FakeSchedules(schedule ?? stored),
            new CatalogMetrics(meterFactory),
            NullLogger<GetWorkingHoursHandler>.Instance)
            .Handle(new GetWorkingHours(ownerId ?? OwnerId, businessId ?? business.Id, professionalId ?? professional.Id), default);

    private void AssertCounted(string outcome)
    {
        var measurement = Assert.Single(counter.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        var tag = Assert.Single(measurement.Tags);
        Assert.Equal("outcome", tag.Key);
        Assert.Equal(outcome, tag.Value);
    }

    [Fact]
    public async Task The_owner_reads_the_stored_week_and_counts_found()
    {
        var result = await Get();

        Assert.True(result.TryGetValue(out var week));
        Assert.Same(stored, week);
        AssertCounted("found");
    }

    [Fact]
    public async Task A_professional_without_intervals_returns_an_empty_week_and_counts_found()
    {
        var result = await Get(schedule: new WeeklySchedule(business.Id, professional.Id));

        Assert.True(result.TryGetValue(out var week));
        Assert.Empty(week.Intervals);
        AssertCounted("found");
    }

    [Fact]
    public async Task A_foreign_owner_gets_business_not_found()
    {
        var result = await Get(ownerId: Guid.NewGuid());

        Assert.Same(CatalogErrors.BusinessNotFound, result.Exception);
        AssertCounted("not_found");
    }

    [Fact]
    public async Task An_unknown_business_gets_business_not_found()
    {
        var result = await Get(businessId: Guid.NewGuid());

        Assert.Same(CatalogErrors.BusinessNotFound, result.Exception);
        AssertCounted("not_found");
    }

    [Fact]
    public async Task An_unknown_professional_gets_professional_not_found()
    {
        var result = await Get(professionalId: Guid.NewGuid());

        Assert.Same(CatalogErrors.ProfessionalNotFound, result.Exception);
        AssertCounted("not_found");
    }

    [Fact]
    public async Task A_professional_of_another_business_gets_professional_not_found()
    {
        var result = await Get(professionalId: foreignProfessional.Id);

        Assert.Same(CatalogErrors.ProfessionalNotFound, result.Exception);
        AssertCounted("not_found");
    }

    private sealed class FakeBusinesses(Business business) : IBusinessRepository
    {
        public void Add(Business item) => throw new NotSupportedException();

        public Task<Business?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult<Business?>(business.Id == id ? business : null);

        public Task<Business?> GetOwnedForUpdateAsync(Guid id, Guid ownerId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeProfessionals(params Professional[] known) : IProfessionalRepository
    {
        public void Add(Professional item) => throw new NotSupportedException();

        public Task<Professional?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(known.FirstOrDefault(p => p.Id == id));

        public Task<Professional?> GetForUpdateAsync(Guid businessId, Guid professionalId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Professional>> ListByBusinessAsync(Guid businessId, bool? isActive, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<int> CountActiveByBusinessAsync(Guid businessId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeSchedules(WeeklySchedule schedule) : IWeeklyScheduleRepository
    {
        public Task<WeeklySchedule> GetAsync(Guid businessId, Guid professionalId, CancellationToken cancellationToken) =>
            Task.FromResult(schedule);

        public Task ReplaceAsync(WeeklySchedule schedule, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
