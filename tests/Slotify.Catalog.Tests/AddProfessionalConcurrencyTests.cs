using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using OperationResult;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;
using Slotify.Catalog.Infrastructure.Persistence;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class AddProfessionalConcurrencyTests(PostgresFixture postgres)
{
    private static readonly Guid OwnerId = Guid.NewGuid();

    private static CatalogDbContext NewContext(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<CatalogDbContext>();
        builder.UseCatalogNpgsql(connectionString);
        return new CatalogDbContext(builder.Options);
    }

    private static async Task<Result<AddedProfessional>> AddAsync(string connectionString, AddProfessional command)
    {
        await using var context = NewContext(connectionString);
        var metrics = new CatalogMetrics(new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>());
        var handler = new AddProfessionalHandler(
            new BusinessRepository(context),
            new ProfessionalRepository(context),
            context,
            context,
            metrics,
            NullLogger<AddProfessionalHandler>.Instance);
        return await handler.Handle(command, default);
    }

    private async Task<(string ConnectionString, Guid BusinessId)> BusinessWithProfessionalsAsync(int count)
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
            context.Professionals.Add(Professional.Register(business.Id, $"Seed {i}").TryGetValue(out var professional)
                ? professional
                : throw new InvalidOperationException());
        }

        await context.SaveChangesAsync();
        return (connectionString, business.Id);
    }

    private static async Task<int> CountAsync(string connectionString, Guid businessId)
    {
        await using var context = NewContext(connectionString);
        return await context.Professionals.CountAsync(professional => professional.BusinessId == businessId);
    }

    [Fact]
    public async Task With_49_professionals_parallel_adds_produce_exactly_one_success_and_the_rest_limit_reached()
    {
        var (connectionString, businessId) = await BusinessWithProfessionalsAsync(49);

        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(i =>
            Task.Run(() => AddAsync(connectionString, new AddProfessional(OwnerId, businessId, $"Parallel {i}")))));

        Assert.Equal(1, results.Count(result => result.IsSuccess));
        var failures = results.Where(result => !result.IsSuccess).ToList();
        Assert.Equal(11, failures.Count);
        Assert.All(failures, failure => Assert.Same(CatalogErrors.ProfessionalLimitReached, failure.Exception));
        Assert.Equal(50, await CountAsync(connectionString, businessId));
    }

    [Fact]
    public async Task A_foreign_or_unknown_business_is_not_found()
    {
        var (connectionString, businessId) = await BusinessWithProfessionalsAsync(0);

        var foreign = await AddAsync(connectionString, new AddProfessional(Guid.NewGuid(), businessId, "Joana"));
        var unknown = await AddAsync(connectionString, new AddProfessional(OwnerId, Guid.NewGuid(), "Joana"));

        Assert.Same(CatalogErrors.BusinessNotFound, foreign.Exception);
        Assert.Same(CatalogErrors.BusinessNotFound, unknown.Exception);
        Assert.Equal(0, await CountAsync(connectionString, businessId));
    }
}
