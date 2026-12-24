using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class ListOfferedServicesHandlerTests
{
    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();

    private ListOfferedServicesHandler Handler(IOfferedServicesReader reader) =>
        new(reader, new CatalogMetrics(meterFactory), NullLogger<ListOfferedServicesHandler>.Instance);

    [Fact]
    public async Task A_found_business_returns_the_read_and_counts_success()
    {
        var businessId = Guid.NewGuid();
        var offered = new OfferedServices(businessId, [new OfferedService(Guid.NewGuid(), "Cut", 30, 5000, "BRL", [])]);
        var reads = new MetricCollector<long>(meterFactory, CatalogMetrics.MeterName, CatalogMetrics.OfferedServicesReadsName);

        var result = await Handler(new FakeReader(offered)).Handle(new ListOfferedServices(businessId), CancellationToken.None);

        Assert.True(result.TryGetValue(out var value));
        Assert.Same(offered, value);
        var measurement = Assert.Single(reads.GetMeasurementSnapshot());
        Assert.Equal("success", measurement.Tags["outcome"]);
    }

    [Fact]
    public async Task An_unknown_business_returns_business_not_found_and_counts_not_found()
    {
        var reads = new MetricCollector<long>(meterFactory, CatalogMetrics.MeterName, CatalogMetrics.OfferedServicesReadsName);

        var result = await Handler(new FakeReader(null)).Handle(new ListOfferedServices(Guid.NewGuid()), CancellationToken.None);

        Assert.Same(CatalogErrors.BusinessNotFound, result.Exception);
        var measurement = Assert.Single(reads.GetMeasurementSnapshot());
        Assert.Equal("not_found", measurement.Tags["outcome"]);
    }

    private sealed class FakeReader(OfferedServices? result) : IOfferedServicesReader
    {
        public Task<OfferedServices?> ReadAsync(Guid businessId, CancellationToken cancellationToken) => Task.FromResult(result);
    }
}
