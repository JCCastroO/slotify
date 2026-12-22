using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class GetOwnedBusinessHandlerTests
{
    private static readonly Guid OwnerId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private static readonly Guid OtherOwnerId = Guid.Parse("1a8fad5b-d9cb-469f-a165-70867728950f");

    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
    private readonly MetricCollector<long> counter;
    private readonly Repository repository = new();

    public GetOwnedBusinessHandlerTests() =>
        counter = new MetricCollector<long>(meterFactory, CatalogMetrics.MeterName, CatalogMetrics.BusinessReadsName);

    private GetOwnedBusinessHandler CreateHandler() =>
        new(repository, new CatalogMetrics(meterFactory), NullLogger<GetOwnedBusinessHandler>.Instance);

    private Business Store(Guid owner)
    {
        Assert.True(Business.Register(owner, "Barbearia Central", "America/Sao_Paulo").TryGetValue(out var business));
        repository.Items.Add(business);
        return business;
    }

    private string Outcome()
    {
        var measurement = Assert.Single(counter.GetMeasurementSnapshot());
        Assert.Equal(["outcome"], measurement.Tags.Keys);
        return (string)measurement.Tags["outcome"]!;
    }

    [Fact]
    public async Task The_owner_gets_the_business_details_and_a_found_outcome()
    {
        var business = Store(OwnerId);

        var result = await CreateHandler().Handle(new GetOwnedBusiness(OwnerId, business.Id), default);

        Assert.True(result.TryGetValue(out var details));
        Assert.Equal(new BusinessDetails(business.Id, "Barbearia Central", "America/Sao_Paulo"), details);
        Assert.Equal("found", Outcome());
    }

    [Fact]
    public async Task Another_owners_business_and_an_unknown_id_give_the_same_not_found_error()
    {
        var business = Store(OtherOwnerId);

        var foreign = await CreateHandler().Handle(new GetOwnedBusiness(OwnerId, business.Id), default);
        var unknown = await CreateHandler().Handle(new GetOwnedBusiness(OwnerId, Guid.NewGuid()), default);

        Assert.Same(CatalogErrors.BusinessNotFound, foreign.Exception);
        Assert.Same(CatalogErrors.BusinessNotFound, unknown.Exception);
        Assert.Equal("catalog.not_found.business", ((CatalogException)foreign.Exception!).Code);
        Assert.Equal(["not_found", "not_found"], counter.GetMeasurementSnapshot().Select(m => (string)m.Tags["outcome"]!));
    }

    private sealed class Repository : IBusinessRepository
    {
        public List<Business> Items { get; } = [];

        public void Add(Business business) => Items.Add(business);

        public Task<Business?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Items.FirstOrDefault(business => business.Id == id));

        public Task<Business?> GetOwnedForUpdateAsync(Guid id, Guid ownerId, CancellationToken cancellationToken) =>
            Task.FromResult(Items.FirstOrDefault(business => business.Id == id && business.OwnerId == ownerId));
    }
}
