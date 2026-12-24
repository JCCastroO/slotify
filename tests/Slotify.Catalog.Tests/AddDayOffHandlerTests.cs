using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using OperationResult;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class AddDayOffHandlerTests
{
    private static readonly Guid OwnerId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private readonly Business business = Business.Register(OwnerId, "Acme", "UTC").TryGetValue(out var created)
        ? created
        : throw new InvalidOperationException();

    private readonly Professional professional;
    private readonly List<string> calls = [];
    private readonly FakeDaysOff daysOff;
    private readonly FakeCatalogTransactions transactions;
    private readonly FakeUnitOfWork unitOfWork;
    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
    private readonly MetricCollector<long> counter;

    public AddDayOffHandlerTests()
    {
        professional = Professional.Register(business.Id, "Ana").TryGetValue(out var value)
            ? value
            : throw new InvalidOperationException();
        daysOff = new FakeDaysOff(calls);
        transactions = new FakeCatalogTransactions(calls);
        unitOfWork = new FakeUnitOfWork(calls);
        counter = new MetricCollector<long>(meterFactory, CatalogMetrics.MeterName, CatalogMetrics.DaysOffAddedName);
    }

    private Task<Result<DayOff>> Add(string? start, string? end, Guid? ownerId = null, Guid? businessId = null, Guid? professionalId = null) =>
        new AddDayOffHandler(
            new FakeBusinesses(business),
            new FakeProfessionals(business, professional),
            daysOff,
            unitOfWork,
            transactions,
            new CatalogMetrics(meterFactory),
            NullLogger<AddDayOffHandler>.Instance)
            .Handle(new AddDayOff(ownerId ?? OwnerId, businessId ?? business.Id, professionalId ?? professional.Id, start, end), default);

    private void AssertCounted(string outcome)
    {
        var measurement = Assert.Single(counter.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        var tag = Assert.Single(measurement.Tags);
        Assert.Equal("outcome", tag.Key);
        Assert.Equal(outcome, tag.Value);
    }

    [Fact]
    public async Task A_valid_range_is_added_saved_and_committed_without_locking_and_counts_success()
    {
        var result = await Add("2027-01-04", "2027-01-08");

        Assert.True(result.TryGetValue(out var dayOff));
        Assert.Equal(["begin", "add", "save", "commit"], calls);
        Assert.Same(dayOff, daysOff.Added);
        Assert.Equal(new DateOnly(2027, 1, 4), dayOff.StartDate);
        Assert.Equal(new DateOnly(2027, 1, 8), dayOff.EndDate);
        Assert.Equal(professional.Id, dayOff.ProfessionalId);
        AssertCounted("success");
    }

    [Fact]
    public async Task A_single_day_uses_the_same_date_twice()
    {
        var result = await Add("2027-01-04", "2027-01-04");

        Assert.True(result.IsSuccess);
    }

    [Theory]
    [InlineData(null, "2027-01-08", "startDate")]
    [InlineData("2027-01-04", null, "endDate")]
    [InlineData("04/01/2027", "2027-01-08", "startDate")]
    [InlineData("2027-01-04", "2027-13-01", "endDate")]
    public async Task A_missing_or_malformed_date_is_invalid_with_the_field_key(string? start, string? end, string key)
    {
        var result = await Add(start, end);

        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal("catalog.validation.day_off_invalid", error.Code);
        Assert.Equal([key], ((Dictionary<string, string[]>)error.Data[CatalogException.FieldErrorsDataKey]!).Keys);
        Assert.Null(daysOff.Added);
        AssertCounted("invalid");
    }

    [Theory]
    [InlineData("2027-01-08", "2027-01-04")]
    [InlineData("2027-01-01", "2028-01-02")]
    public async Task An_end_before_the_start_or_more_than_366_days_is_invalid(string start, string end)
    {
        var result = await Add(start, end);

        Assert.Equal("catalog.validation.day_off_invalid", Assert.IsType<CatalogException>(result.Exception).Code);
        Assert.Null(daysOff.Added);
        AssertCounted("invalid");
    }

    [Fact]
    public async Task A_range_of_366_days_is_accepted()
    {
        var result = await Add("2027-01-01", "2028-01-01");

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task A_foreign_owner_or_unknown_business_gets_business_not_found_without_writing()
    {
        var foreign = await Add("2027-01-04", "2027-01-08", ownerId: Guid.NewGuid());
        var unknown = await Add("2027-01-04", "2027-01-08", businessId: Guid.NewGuid());

        Assert.Same(CatalogErrors.BusinessNotFound, foreign.Exception);
        Assert.Same(CatalogErrors.BusinessNotFound, unknown.Exception);
        Assert.Null(daysOff.Added);
        Assert.Equal(2, counter.GetMeasurementSnapshot().Count);
        Assert.All(counter.GetMeasurementSnapshot(), m => Assert.Equal("not_found", m.Tags["outcome"]));
    }

    [Fact]
    public async Task An_unknown_professional_gets_professional_not_found_without_writing()
    {
        var result = await Add("2027-01-04", "2027-01-08", professionalId: Guid.NewGuid());

        Assert.Same(CatalogErrors.ProfessionalNotFound, result.Exception);
        Assert.DoesNotContain("save", calls);
        AssertCounted("not_found");
    }

    [Fact]
    public async Task An_overlap_reported_by_the_save_rolls_back_and_counts_overlap()
    {
        unitOfWork.Outcome = Result.Error(CatalogErrors.DayOffOverlap);

        var result = await Add("2027-01-04", "2027-01-08");

        Assert.Same(CatalogErrors.DayOffOverlap, result.Exception);
        Assert.Equal("rollback", calls[^1]);
        AssertCounted("overlap");
    }

    [Fact]
    public async Task An_unknown_commit_outcome_is_verified_by_the_day_off_id_and_returns_the_same_id()
    {
        transactions.CommitUnknown = true;
        transactions.OnCommitUnknown = () => daysOff.Persisted = true;

        var result = await Add("2027-01-04", "2027-01-08");

        Assert.True(result.TryGetValue(out var dayOff));
        Assert.Equal(dayOff.Id, Assert.Single(transactions.VerifiedWith.Cast<DayOff>()).Id);
        Assert.Equal(1, transactions.Begun);
        AssertCounted("success");
    }

    [Fact]
    public async Task A_retried_transaction_counts_once()
    {
        transactions.Attempts = 2;

        var result = await Add("2027-01-04", "2027-01-08");

        Assert.True(result.IsSuccess);
        Assert.Equal(2, transactions.Begun);
        AssertCounted("success");
    }

    private sealed class FakeBusinesses(Business business) : IBusinessRepository
    {
        public void Add(Business item) => throw new NotSupportedException();

        public Task<Business?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult<Business?>(business.Id == id ? business : null);

        public Task<Business?> GetOwnedForUpdateAsync(Guid id, Guid ownerId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeProfessionals(Business business, Professional professional) : IProfessionalRepository
    {
        public void Add(Professional item) => throw new NotSupportedException();

        public Task<Professional?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult<Professional?>(professional.Id == id && professional.BusinessId == business.Id ? professional : null);

        public Task<Professional?> GetForUpdateAsync(Guid businessId, Guid professionalId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Professional>> ListByBusinessAsync(Guid businessId, bool? isActive, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<int> CountActiveByBusinessAsync(Guid businessId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeDaysOff(List<string> calls) : IDayOffRepository
    {
        public DayOff? Added { get; private set; }

        public bool Persisted { get; set; }

        public void Add(DayOff dayOff)
        {
            calls.Add("add");
            Added = dayOff;
        }

        public Task<IReadOnlyList<DayOff>> ListAsync(Guid businessId, Guid professionalId, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> RemoveAsync(Guid businessId, Guid professionalId, Guid id, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Persisted && Added?.Id == id);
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
