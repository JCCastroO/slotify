using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using OperationResult;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class ListDaysOffHandlerTests
{
    private static readonly Guid OwnerId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private readonly Business business = Business.Register(OwnerId, "Acme", "UTC").TryGetValue(out var created)
        ? created
        : throw new InvalidOperationException();

    private readonly Professional professional;
    private readonly FakeDaysOff daysOff = new();
    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
    private readonly MetricCollector<long> counter;

    public ListDaysOffHandlerTests()
    {
        professional = Professional.Register(business.Id, "Ana").TryGetValue(out var value)
            ? value
            : throw new InvalidOperationException();
        counter = new MetricCollector<long>(meterFactory, CatalogMetrics.MeterName, CatalogMetrics.DaysOffListsName);
    }

    private Task<Result<IReadOnlyList<DayOff>>> List(string? from, string? to, Guid? ownerId = null, Guid? businessId = null, Guid? professionalId = null) =>
        new ListDaysOffHandler(
            new FakeBusinesses(business),
            new FakeProfessionals(business, professional),
            daysOff,
            new CatalogMetrics(meterFactory),
            NullLogger<ListDaysOffHandler>.Instance)
            .Handle(new ListDaysOff(ownerId ?? OwnerId, businessId ?? business.Id, professionalId ?? professional.Id, from, to), default);

    private void AssertCounted(string outcome)
    {
        var measurement = Assert.Single(counter.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        var tag = Assert.Single(measurement.Tags);
        Assert.Equal("outcome", tag.Key);
        Assert.Equal(outcome, tag.Value);
    }

    private static string[] FieldKeys(Result<IReadOnlyList<DayOff>> result)
    {
        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal("catalog.validation.day_off_range_invalid", error.Code);
        return [.. ((Dictionary<string, string[]>)error.Data[CatalogException.FieldErrorsDataKey]!).Keys];
    }

    [Fact]
    public async Task A_valid_range_queries_the_repository_with_the_parsed_dates_and_counts_success()
    {
        var existing = DayOff.Create(business.Id, professional.Id, new DateOnly(2027, 1, 4), new DateOnly(2027, 1, 8)).TryGetValue(out var d)
            ? d
            : throw new InvalidOperationException();
        daysOff.Stored = [existing];

        var result = await List("2027-01-01", "2027-01-31");

        Assert.True(result.TryGetValue(out var items));
        Assert.Same(existing, Assert.Single(items));
        Assert.Equal((business.Id, professional.Id, new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31)), daysOff.LastQuery);
        AssertCounted("success");
    }

    [Fact]
    public async Task A_single_day_range_and_a_range_of_366_days_are_accepted()
    {
        Assert.True((await List("2027-01-04", "2027-01-04")).IsSuccess);
        Assert.True((await List("2027-01-01", "2028-01-01")).IsSuccess);
    }

    [Theory]
    [InlineData(null, "2027-01-08", "from")]
    [InlineData("2027-01-04", null, "to")]
    [InlineData("04/01/2027", "2027-01-08", "from")]
    [InlineData("2027-01-04", "2027-13-01", "to")]
    [InlineData("", "", "from,to")]
    public async Task A_missing_or_malformed_date_is_invalid_with_the_field_key(string? from, string? to, string keys)
    {
        var result = await List(from, to);

        Assert.Equal(keys.Split(','), FieldKeys(result));
        Assert.Null(daysOff.LastQuery);
        AssertCounted("invalid");
    }

    [Theory]
    [InlineData("2027-01-08", "2027-01-04")]
    [InlineData("2027-01-01", "2028-01-02")]
    public async Task A_reversed_range_or_one_of_367_days_is_invalid_on_the_to_key(string from, string to)
    {
        var result = await List(from, to);

        Assert.Equal(["to"], FieldKeys(result));
        Assert.Null(daysOff.LastQuery);
        AssertCounted("invalid");
    }

    [Fact]
    public async Task A_foreign_owner_or_unknown_business_gets_business_not_found_and_counts_not_found()
    {
        var foreign = await List("2027-01-01", "2027-01-31", ownerId: Guid.NewGuid());
        var unknown = await List("2027-01-01", "2027-01-31", businessId: Guid.NewGuid());

        Assert.Same(CatalogErrors.BusinessNotFound, foreign.Exception);
        Assert.Same(CatalogErrors.BusinessNotFound, unknown.Exception);
        Assert.Null(daysOff.LastQuery);
        Assert.Equal(2, counter.GetMeasurementSnapshot().Count);
        Assert.All(counter.GetMeasurementSnapshot(), m => Assert.Equal("not_found", m.Tags["outcome"]));
    }

    [Fact]
    public async Task An_unknown_professional_gets_professional_not_found_and_counts_not_found()
    {
        var result = await List("2027-01-01", "2027-01-31", professionalId: Guid.NewGuid());

        Assert.Same(CatalogErrors.ProfessionalNotFound, result.Exception);
        Assert.Null(daysOff.LastQuery);
        AssertCounted("not_found");
    }

    [Fact]
    public async Task A_missing_business_wins_over_an_invalid_range()
    {
        var result = await List(null, null, businessId: Guid.NewGuid());

        Assert.Same(CatalogErrors.BusinessNotFound, result.Exception);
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

    private sealed class FakeDaysOff : IDayOffRepository
    {
        public IReadOnlyList<DayOff> Stored { get; set; } = [];

        public (Guid BusinessId, Guid ProfessionalId, DateOnly From, DateOnly To)? LastQuery { get; private set; }

        public void Add(DayOff dayOff) => throw new NotSupportedException();

        public Task<IReadOnlyList<DayOff>> ListAsync(Guid businessId, Guid professionalId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
        {
            LastQuery = (businessId, professionalId, from, to);
            return Task.FromResult(Stored);
        }

        public Task<bool> RemoveAsync(Guid businessId, Guid professionalId, Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
