using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Slotify.Catalog.Application;
using Slotify.Catalog.Contracts;
using Slotify.Catalog.Domain;
using Slotify.Catalog.Infrastructure.Persistence;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class BusinessOwnershipTests(PostgresFixture postgres)
{
    private static readonly Guid OwnerId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private static readonly Guid OtherUserId = Guid.Parse("1a8fad5b-d9cb-469f-a165-70867728950f");

    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();

    private static CatalogDbContext NewContext(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<CatalogDbContext>();
        builder.UseCatalogNpgsql(connectionString);
        return new CatalogDbContext(builder.Options);
    }

    private async Task<(IBusinessOwnership Ownership, Guid BusinessId, MetricCollector<long> Calls)> ArrangeAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        Assert.True(Business.Register(OwnerId, "Barbearia Central", "America/Sao_Paulo").TryGetValue(out var business));
        new BusinessRepository(context).Add(business);
        Assert.True((await ((ICatalogUnitOfWork)context).SaveChangesAsync(default)).IsSuccess);

        var calls = new MetricCollector<long>(meterFactory, CatalogMetrics.MeterName, CatalogMetrics.ContractCallsName);
        IBusinessOwnership ownership = new BusinessOwnership(new BusinessOwnershipReader(context), new CatalogMetrics(meterFactory));
        return (ownership, business.Id, calls);
    }

    private static (string Operation, string Outcome) Tags(MetricCollector<long> calls)
    {
        var measurement = Assert.Single(calls.GetMeasurementSnapshot());
        Assert.Equal(["operation", "outcome"], measurement.Tags.Keys.Order());
        return ((string)measurement.Tags["operation"]!, (string)measurement.Tags["outcome"]!);
    }

    [Fact]
    public async Task The_owner_of_the_business_is_its_owner()
    {
        var (ownership, businessId, calls) = await ArrangeAsync();

        Assert.True(await ownership.IsOwnerOfAsync(businessId, OwnerId, default));
        Assert.Equal(("is_owner_of", "owner"), Tags(calls));
    }

    [Fact]
    public async Task Another_user_is_not_the_owner()
    {
        var (ownership, businessId, calls) = await ArrangeAsync();

        Assert.False(await ownership.IsOwnerOfAsync(businessId, OtherUserId, default));
        Assert.Equal(("is_owner_of", "not_owner"), Tags(calls));
    }

    [Fact]
    public async Task An_unknown_business_has_no_owner()
    {
        var (ownership, _, calls) = await ArrangeAsync();

        Assert.False(await ownership.IsOwnerOfAsync(Guid.NewGuid(), OwnerId, default));
        Assert.Equal(("is_owner_of", "not_owner"), Tags(calls));
    }

    [Fact]
    public void The_implementation_is_internal_sealed_and_registered_by_AddCatalogApplication()
    {
        var services = new ServiceCollection().AddCatalogApplication();

        var descriptor = Assert.Single(services, service => service.ServiceType == typeof(IBusinessOwnership));
        Assert.Equal(typeof(BusinessOwnership), descriptor.ImplementationType);
        Assert.False(typeof(BusinessOwnership).IsVisible);
        Assert.True(typeof(BusinessOwnership).IsSealed);
    }
}
