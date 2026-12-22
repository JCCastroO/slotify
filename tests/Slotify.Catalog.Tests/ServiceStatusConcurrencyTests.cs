using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using OperationResult;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;
using Slotify.Catalog.Infrastructure.Persistence;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class ServiceStatusConcurrencyTests(PostgresFixture postgres)
{
    private static readonly Guid OwnerId = Guid.NewGuid();

    private static CatalogDbContext NewContext(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<CatalogDbContext>();
        builder.UseCatalogNpgsql(connectionString);
        return new CatalogDbContext(builder.Options);
    }

    private static CatalogMetrics NewMetrics() =>
        new(new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>());

    private static async Task<Result> DeactivateAsync(string connectionString, Guid businessId, Guid serviceId)
    {
        await using var context = NewContext(connectionString);
        var handler = new DeactivateServiceHandler(
            new BusinessRepository(context),
            new ServiceRepository(context),
            context,
            NewMetrics(),
            NullLogger<DeactivateServiceHandler>.Instance);
        return await handler.Handle(new DeactivateService(OwnerId, businessId, serviceId), default);
    }

    private static async Task<Result> ReactivateAsync(string connectionString, Guid businessId, Guid serviceId)
    {
        await using var context = NewContext(connectionString);
        var handler = new ReactivateServiceHandler(
            new BusinessRepository(context),
            new ServiceRepository(context),
            context,
            context,
            NewMetrics(),
            NullLogger<ReactivateServiceHandler>.Instance);
        return await handler.Handle(new ReactivateService(OwnerId, businessId, serviceId), default);
    }

    private static async Task<Result> AddAsync(string connectionString, Guid businessId, string name)
    {
        await using var context = NewContext(connectionString);
        var handler = new AddServiceHandler(
            new BusinessRepository(context),
            new ServiceRepository(context),
            context,
            context,
            NewMetrics(),
            NullLogger<AddServiceHandler>.Instance);
        var added = await handler.Handle(new AddService(OwnerId, businessId, name, 30, 2000), default);
        return added.IsSuccess ? Result.Success() : Result.Error(added.Exception!);
    }

    private async Task<(string ConnectionString, Guid BusinessId, List<Guid> ServiceIds)> SeedAsync(int active, int inactive = 0)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        var business = Business.Register(OwnerId, "Acme", "America/Sao_Paulo").TryGetValue(out var created)
            ? created
            : throw new InvalidOperationException();
        context.Businesses.Add(business);
        var ids = new List<Guid>();
        for (var i = 0; i < active + inactive; i++)
        {
            var service = Service.Create(business.Id, $"Seed {i}", 30, 1000).TryGetValue(out var value)
                ? value
                : throw new InvalidOperationException();
            if (i >= active)
            {
                service.Deactivate();
            }

            context.Services.Add(service);
            ids.Add(service.Id);
        }

        await context.SaveChangesAsync();
        return (connectionString, business.Id, ids);
    }

    private static async Task<bool> IsActiveAsync(string connectionString, Guid serviceId)
    {
        await using var context = NewContext(connectionString);
        return (await context.Services.AsNoTracking().SingleAsync(item => item.Id == serviceId)).IsActive;
    }

    private static async Task<long> ScalarAsync(string connectionString, string sql)
    {
        await using var context = NewContext(connectionString);
        await using var connection = context.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)(await command.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task Two_parallel_deactivations_both_succeed_and_leave_one_inactive_row()
    {
        var (connectionString, businessId, ids) = await SeedAsync(1);

        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
            Task.Run(() => DeactivateAsync(connectionString, businessId, ids[0]))));

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.False(await IsActiveAsync(connectionString, ids[0]));
        Assert.Equal(1L, await ScalarAsync(connectionString, "SELECT count(*) FROM catalog.services"));
    }

    [Fact]
    public async Task Repeating_each_transition_succeeds_and_state_follows_the_last_one()
    {
        var (connectionString, businessId, ids) = await SeedAsync(1);

        Assert.True((await DeactivateAsync(connectionString, businessId, ids[0])).IsSuccess);
        Assert.True((await DeactivateAsync(connectionString, businessId, ids[0])).IsSuccess);
        Assert.False(await IsActiveAsync(connectionString, ids[0]));
        Assert.True((await ReactivateAsync(connectionString, businessId, ids[0])).IsSuccess);
        Assert.True((await ReactivateAsync(connectionString, businessId, ids[0])).IsSuccess);
        Assert.True(await IsActiveAsync(connectionString, ids[0]));
    }

    [Fact]
    public async Task Deactivating_and_reactivating_leave_professional_services_rows_untouched()
    {
        var (connectionString, businessId, ids) = await SeedAsync(1);
        await using (var context = NewContext(connectionString))
        {
            var service = await context.Services.SingleAsync();
            var professional = Professional.Register(businessId, "Ana").TryGetValue(out var created)
                ? created
                : throw new InvalidOperationException();
            Assert.True(professional.AssignService(service).IsSuccess);
            context.Professionals.Add(professional);
            await context.SaveChangesAsync();
        }

        const string Snapshot = "SELECT count(*) FROM catalog.professional_services";
        Assert.Equal(1L, await ScalarAsync(connectionString, Snapshot));

        await DeactivateAsync(connectionString, businessId, ids[0]);
        Assert.Equal(1L, await ScalarAsync(connectionString, Snapshot));

        await ReactivateAsync(connectionString, businessId, ids[0]);
        Assert.Equal(1L, await ScalarAsync(connectionString, Snapshot));
    }

    [Fact]
    public async Task Inactive_services_do_not_count_toward_the_limit_on_create()
    {
        var (connectionString, businessId, _) = await SeedAsync(99, inactive: 5);

        var first = await AddAsync(connectionString, businessId, "New one");
        var second = await AddAsync(connectionString, businessId, "New two");

        Assert.True(first.IsSuccess);
        Assert.Same(CatalogErrors.ServiceLimitReached, second.Exception);
    }

    [Fact]
    public async Task Reactivating_at_the_limit_returns_limit_reached_and_the_row_stays_inactive()
    {
        var (connectionString, businessId, ids) = await SeedAsync(100, inactive: 1);

        var result = await ReactivateAsync(connectionString, businessId, ids[^1]);

        Assert.Same(CatalogErrors.ServiceLimitReached, result.Exception);
        Assert.False(await IsActiveAsync(connectionString, ids[^1]));
    }

    [Fact]
    public async Task Reactivating_an_already_active_service_at_the_limit_succeeds_without_checking_it()
    {
        var (connectionString, businessId, ids) = await SeedAsync(100);

        var result = await ReactivateAsync(connectionString, businessId, ids[0]);

        Assert.True(result.IsSuccess);
        Assert.True(await IsActiveAsync(connectionString, ids[0]));
    }

    [Fact]
    public async Task At_99_active_services_a_create_and_a_reactivation_in_parallel_give_exactly_one_success()
    {
        var (connectionString, businessId, ids) = await SeedAsync(99, inactive: 1);
        var inactiveId = ids[^1];

        var create = Task.Run(async () => await AddAsync(connectionString, businessId, "Parallel"));
        var reactivate = Task.Run(() => ReactivateAsync(connectionString, businessId, inactiveId));
        var results = await Task.WhenAll(create, reactivate);

        Assert.Equal(1, results.Count(result => result.IsSuccess));
        var failure = Assert.Single(results, result => !result.IsSuccess);
        Assert.Same(CatalogErrors.ServiceLimitReached, failure.Exception);
        Assert.Equal(100L, await ScalarAsync(connectionString, "SELECT count(*) FROM catalog.services WHERE is_active"));
    }

    [Fact]
    public async Task Many_parallel_reactivations_and_creates_at_99_never_exceed_100_active()
    {
        var (connectionString, businessId, ids) = await SeedAsync(99, inactive: 3);

        var tasks = ids.Skip(99).Select(id => Task.Run(() => ReactivateAsync(connectionString, businessId, id)))
            .Concat(Enumerable.Range(0, 3).Select(i => Task.Run(async () => await AddAsync(connectionString, businessId, $"Parallel {i}"))));
        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, results.Count(result => result.IsSuccess));
        Assert.Equal(100L, await ScalarAsync(connectionString, "SELECT count(*) FROM catalog.services WHERE is_active"));
    }
}
