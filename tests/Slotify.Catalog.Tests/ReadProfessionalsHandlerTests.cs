using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class ReadProfessionalsHandlerTests
{
    private static readonly Guid OwnerId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private static readonly Guid OtherOwnerId = Guid.Parse("1a8fad5b-d9cb-469f-a165-70867728950f");

    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
    private readonly MetricCollector<long> reads;
    private readonly MetricCollector<long> lists;
    private readonly Businesses businesses = new();
    private readonly Professionals professionals = new();

    public ReadProfessionalsHandlerTests()
    {
        reads = new MetricCollector<long>(meterFactory, CatalogMetrics.MeterName, CatalogMetrics.ProfessionalReadsName);
        lists = new MetricCollector<long>(meterFactory, CatalogMetrics.MeterName, CatalogMetrics.ProfessionalListsName);
    }

    private ListProfessionalsHandler ListHandler() =>
        new(businesses, professionals, new CatalogMetrics(meterFactory), NullLogger<ListProfessionalsHandler>.Instance);

    private GetProfessionalHandler GetHandler() =>
        new(businesses, professionals, new CatalogMetrics(meterFactory), NullLogger<GetProfessionalHandler>.Instance);

    private Business StoreBusiness(Guid owner)
    {
        Assert.True(Business.Register(owner, "Acme", "UTC").TryGetValue(out var business));
        businesses.Items.Add(business);
        return business;
    }

    private Professional StoreProfessional(Business business, string name)
    {
        Assert.True(Professional.Register(business.Id, name).TryGetValue(out var professional));
        professionals.Items.Add(professional);
        return professional;
    }

    private static string Outcome(MetricCollector<long> counter)
    {
        var measurement = Assert.Single(counter.GetMeasurementSnapshot());
        Assert.Equal(["outcome"], measurement.Tags.Keys);
        return (string)measurement.Tags["outcome"]!;
    }

    [Fact]
    public async Task List_returns_the_professionals_of_the_business_and_counts_found()
    {
        var business = StoreBusiness(OwnerId);
        var professional = StoreProfessional(business, "Corte");

        var result = await ListHandler().Handle(new ListProfessionals(OwnerId, business.Id), default);

        Assert.True(result.TryGetValue(out var items));
        var item = Assert.Single(items);
        Assert.Equal((professional.Id, business.Id, "Corte"), (item.Id, item.BusinessId, item.Name));
        Assert.Equal("found", Outcome(lists));
    }

    [Fact]
    public async Task List_of_another_owners_or_unknown_business_is_not_found()
    {
        var business = StoreBusiness(OtherOwnerId);

        var foreign = await ListHandler().Handle(new ListProfessionals(OwnerId, business.Id), default);
        var unknown = await ListHandler().Handle(new ListProfessionals(OwnerId, Guid.NewGuid()), default);

        Assert.Same(CatalogErrors.BusinessNotFound, foreign.Exception);
        Assert.Same(CatalogErrors.BusinessNotFound, unknown.Exception);
        Assert.Equal(["not_found", "not_found"], lists.GetMeasurementSnapshot().Select(m => (string)m.Tags["outcome"]!));
    }

    [Fact]
    public async Task Get_returns_the_professional_and_counts_found()
    {
        var business = StoreBusiness(OwnerId);
        var professional = StoreProfessional(business, "Corte");

        var result = await GetHandler().Handle(new GetProfessional(OwnerId, business.Id, professional.Id), default);

        Assert.True(result.TryGetValue(out var details));
        Assert.Equal((professional.Id, business.Id, "Corte"), (details.Id, details.BusinessId, details.Name));
        Assert.Empty(details.ServiceIds);
        Assert.Equal("found", Outcome(reads));
    }

    [Fact]
    public async Task Get_in_another_owners_business_is_business_not_found()
    {
        var business = StoreBusiness(OtherOwnerId);
        var professional = StoreProfessional(business, "Corte");

        var result = await GetHandler().Handle(new GetProfessional(OwnerId, business.Id, professional.Id), default);

        Assert.Same(CatalogErrors.BusinessNotFound, result.Exception);
        Assert.Equal("not_found", Outcome(reads));
    }

    [Fact]
    public async Task Get_of_an_unknown_professional_or_one_from_another_business_is_professional_not_found()
    {
        var mine = StoreBusiness(OwnerId);
        var other = StoreBusiness(OwnerId);
        var inOther = StoreProfessional(other, "Corte");

        var unknown = await GetHandler().Handle(new GetProfessional(OwnerId, mine.Id, Guid.NewGuid()), default);
        var crossed = await GetHandler().Handle(new GetProfessional(OwnerId, mine.Id, inOther.Id), default);

        Assert.Same(CatalogErrors.ProfessionalNotFound, unknown.Exception);
        Assert.Same(CatalogErrors.ProfessionalNotFound, crossed.Exception);
        Assert.Equal(["not_found", "not_found"], reads.GetMeasurementSnapshot().Select(m => (string)m.Tags["outcome"]!));
    }

    private sealed class Businesses : IBusinessRepository
    {
        public List<Business> Items { get; } = [];

        public void Add(Business business) => throw new NotSupportedException();

        public Task<Business?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Items.FirstOrDefault(business => business.Id == id));

        public Task<Business?> GetOwnedForUpdateAsync(Guid id, Guid ownerId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class Professionals : IProfessionalRepository
    {
        public List<Professional> Items { get; } = [];

        public void Add(Professional professional) => throw new NotSupportedException();

        public Task<Professional?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Items.FirstOrDefault(professional => professional.Id == id));

        public Task<Professional?> GetForUpdateAsync(Guid businessId, Guid professionalId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Professional>> ListByBusinessAsync(Guid businessId, bool? isActive, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Professional>>(Items.Where(professional => professional.BusinessId == businessId && (isActive is null || professional.IsActive == isActive)).ToList());

        public Task<int> CountActiveByBusinessAsync(Guid businessId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
