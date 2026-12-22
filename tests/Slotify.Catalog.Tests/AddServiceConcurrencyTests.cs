using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using OperationResult;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;
using Slotify.Catalog.Infrastructure.Persistence;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class AddServiceConcurrencyTests(PostgresFixture postgres)
{
    private static readonly Guid OwnerId = Guid.NewGuid();

    private static CatalogDbContext NewContext(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<CatalogDbContext>();
        builder.UseCatalogNpgsql(connectionString);
        return new CatalogDbContext(builder.Options);
    }

    private static async Task<Result<AddedService>> AddAsync(string connectionString, AddService command)
    {
        await using var context = NewContext(connectionString);
        var metrics = new CatalogMetrics(new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>());
        var handler = new AddServiceHandler(
            new BusinessRepository(context),
            new ServiceRepository(context),
            context,
            context,
            metrics,
            NullLogger<AddServiceHandler>.Instance);
        return await handler.Handle(command, default);
    }

    private async Task<(string ConnectionString, Guid BusinessId)> BusinessWithServicesAsync(int count)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        var business = Business.Register(OwnerId, "Acme", "America/Sao_Paulo").TryGetValue(out var created)
            ? created
            : throw new InvalidOperationException();
        context.Businesses.Add(business);
        for (var i = 0; i < count; i++)
        {
            context.Services.Add(Service.Create(business.Id, $"Seed {i}", 30, 1000).TryGetValue(out var service)
                ? service
                : throw new InvalidOperationException());
        }

        await context.SaveChangesAsync();
        return (connectionString, business.Id);
    }

    private static async Task<int> CountAsync(string connectionString, Guid businessId)
    {
        await using var context = NewContext(connectionString);
        return await context.Services.CountAsync(service => service.BusinessId == businessId);
    }

    [Fact]
    public async Task With_99_services_parallel_adds_produce_exactly_one_success_and_the_rest_limit_reached()
    {
        var (connectionString, businessId) = await BusinessWithServicesAsync(99);

        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(i =>
            Task.Run(() => AddAsync(connectionString, new AddService(OwnerId, businessId, $"Parallel {i}", 30, 2000)))));

        Assert.Equal(1, results.Count(result => result.IsSuccess));
        var failures = results.Where(result => !result.IsSuccess).ToList();
        Assert.Equal(11, failures.Count);
        Assert.All(failures, failure => Assert.Same(CatalogErrors.ServiceLimitReached, failure.Exception));
        Assert.Equal(100, await CountAsync(connectionString, businessId));
    }

    [Fact]
    public async Task Adds_below_the_limit_persist_and_a_duplicate_name_is_a_conflict()
    {
        var (connectionString, businessId) = await BusinessWithServicesAsync(0);

        var first = await AddAsync(connectionString, new AddService(OwnerId, businessId, "Corte", 30, 5000));
        var duplicate = await AddAsync(connectionString, new AddService(OwnerId, businessId, "corte", 45, 6000));

        Assert.True(first.IsSuccess);
        Assert.Same(CatalogErrors.ServiceNameTaken, duplicate.Exception);
        Assert.Equal(1, await CountAsync(connectionString, businessId));
    }

    [Fact]
    public async Task A_foreign_or_unknown_business_is_not_found()
    {
        var (connectionString, businessId) = await BusinessWithServicesAsync(0);

        var foreign = await AddAsync(connectionString, new AddService(Guid.NewGuid(), businessId, "Corte", 30, 5000));
        var unknown = await AddAsync(connectionString, new AddService(OwnerId, Guid.NewGuid(), "Corte", 30, 5000));

        Assert.Same(CatalogErrors.BusinessNotFound, foreign.Exception);
        Assert.Same(CatalogErrors.BusinessNotFound, unknown.Exception);
        Assert.Equal(0, await CountAsync(connectionString, businessId));
    }
}
