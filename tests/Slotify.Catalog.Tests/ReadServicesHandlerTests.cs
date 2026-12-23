using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class ReadServicesHandlerTests
{
    private static readonly Guid OwnerId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private static readonly Guid OtherOwnerId = Guid.Parse("1a8fad5b-d9cb-469f-a165-70867728950f");

    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
    private readonly MetricCollector<long> reads;
    private readonly MetricCollector<long> lists;
    private readonly Businesses businesses = new();
    private readonly Services services = new();

    public ReadServicesHandlerTests()
    {
        reads = new MetricCollector<long>(meterFactory, CatalogMetrics.MeterName, CatalogMetrics.ServiceReadsName);
        lists = new MetricCollector<long>(meterFactory, CatalogMetrics.MeterName, CatalogMetrics.ServiceListsName);
    }

    private ListServicesHandler ListHandler() =>
        new(businesses, services, new CatalogMetrics(meterFactory), NullLogger<ListServicesHandler>.Instance);

    private GetServiceHandler GetHandler() =>
        new(businesses, services, new CatalogMetrics(meterFactory), NullLogger<GetServiceHandler>.Instance);

    private Business StoreBusiness(Guid owner)
    {
        Assert.True(Business.Register(owner, "Acme", "UTC").TryGetValue(out var business));
        businesses.Items.Add(business);
        return business;
    }

    private Service StoreService(Business business, string name)
    {
        Assert.True(Service.Create(business.Id, name, 30, 5000).TryGetValue(out var service));
        services.Items.Add(service);
        return service;
    }

    private static string Outcome(MetricCollector<long> counter)
    {
        var measurement = Assert.Single(counter.GetMeasurementSnapshot());
        Assert.Equal(["outcome"], measurement.Tags.Keys);
        return (string)measurement.Tags["outcome"]!;
    }

    [Fact]
    public async Task List_returns_the_services_of_the_business_and_counts_found()
    {
        var business = StoreBusiness(OwnerId);
        var service = StoreService(business, "Corte");

        var result = await ListHandler().Handle(new ListServices(OwnerId, business.Id), default);

        Assert.True(result.TryGetValue(out var items));
        Assert.Equal([new ServiceDetails(service.Id, business.Id, "Corte", 30, 5000, "BRL", true)], items);
        Assert.Equal("found", Outcome(lists));
    }

    [Fact]
    public async Task List_of_another_owners_or_unknown_business_is_not_found()
    {
        var business = StoreBusiness(OtherOwnerId);

        var foreign = await ListHandler().Handle(new ListServices(OwnerId, business.Id), default);
        var unknown = await ListHandler().Handle(new ListServices(OwnerId, Guid.NewGuid()), default);

        Assert.Same(CatalogErrors.BusinessNotFound, foreign.Exception);
        Assert.Same(CatalogErrors.BusinessNotFound, unknown.Exception);
        Assert.Equal(["not_found", "not_found"], lists.GetMeasurementSnapshot().Select(m => (string)m.Tags["outcome"]!));
    }

    [Fact]
    public async Task Get_returns_the_service_and_counts_found()
    {
        var business = StoreBusiness(OwnerId);
        var service = StoreService(business, "Corte");

        var result = await GetHandler().Handle(new GetService(OwnerId, business.Id, service.Id), default);

        Assert.True(result.TryGetValue(out var details));
        Assert.Equal(new ServiceDetails(service.Id, business.Id, "Corte", 30, 5000, "BRL", true), details);
        Assert.Equal("found", Outcome(reads));
    }

    [Fact]
    public async Task Get_in_another_owners_business_is_business_not_found()
    {
        var business = StoreBusiness(OtherOwnerId);
        var service = StoreService(business, "Corte");

        var result = await GetHandler().Handle(new GetService(OwnerId, business.Id, service.Id), default);

        Assert.Same(CatalogErrors.BusinessNotFound, result.Exception);
        Assert.Equal("not_found", Outcome(reads));
    }

    [Fact]
    public async Task Get_of_an_unknown_service_or_one_from_another_business_is_service_not_found()
    {
        var mine = StoreBusiness(OwnerId);
        var other = StoreBusiness(OwnerId);
        var inOther = StoreService(other, "Corte");

        var unknown = await GetHandler().Handle(new GetService(OwnerId, mine.Id, Guid.NewGuid()), default);
        var crossed = await GetHandler().Handle(new GetService(OwnerId, mine.Id, inOther.Id), default);

        Assert.Same(CatalogErrors.ServiceNotFound, unknown.Exception);
        Assert.Same(CatalogErrors.ServiceNotFound, crossed.Exception);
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

    private sealed class Services : IServiceRepository
    {
        public List<Service> Items { get; } = [];

        public void Add(Service service) => throw new NotSupportedException();

        public Task<Service?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Items.FirstOrDefault(service => service.Id == id));

        public Task<IReadOnlyList<Service>> ListByBusinessAsync(Guid businessId, bool? isActive, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Service>>(Items.Where(service => service.BusinessId == businessId && (isActive is null || service.IsActive == isActive)).ToList());

        public Task<int> CountActiveByBusinessAsync(Guid businessId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Service?> FindByNameAsync(Guid businessId, ServiceName name, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
