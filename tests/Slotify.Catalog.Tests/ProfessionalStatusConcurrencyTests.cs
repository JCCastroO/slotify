using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using OperationResult;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;
using Slotify.Catalog.Infrastructure.Persistence;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class ProfessionalStatusConcurrencyTests(PostgresFixture postgres)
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

    private static async Task<Result> DeactivateAsync(string connectionString, Guid businessId, Guid professionalId)
    {
        await using var context = NewContext(connectionString);
        var handler = new DeactivateProfessionalHandler(
            new BusinessRepository(context),
            new ProfessionalRepository(context),
            context,
            NewMetrics(),
            NullLogger<DeactivateProfessionalHandler>.Instance);
        return await handler.Handle(new DeactivateProfessional(OwnerId, businessId, professionalId), default);
    }

    private static async Task<Result> ReactivateAsync(string connectionString, Guid businessId, Guid professionalId)
    {
        await using var context = NewContext(connectionString);
        var handler = new ReactivateProfessionalHandler(
            new BusinessRepository(context),
            new ProfessionalRepository(context),
            context,
            context,
            NewMetrics(),
            NullLogger<ReactivateProfessionalHandler>.Instance);
        return await handler.Handle(new ReactivateProfessional(OwnerId, businessId, professionalId), default);
    }

    private static async Task<Result> AddAsync(string connectionString, Guid businessId, string name)
    {
        await using var context = NewContext(connectionString);
        var handler = new AddProfessionalHandler(
            new BusinessRepository(context),
            new ProfessionalRepository(context),
            context,
            context,
            NewMetrics(),
            NullLogger<AddProfessionalHandler>.Instance);
        var added = await handler.Handle(new AddProfessional(OwnerId, businessId, name), default);
        return added.IsSuccess ? Result.Success() : Result.Error(added.Exception!);
    }

    private async Task<(string ConnectionString, Guid BusinessId, List<Guid> Ids)> SeedAsync(int active, int inactive = 0)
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
            var professional = Professional.Register(business.Id, $"Seed {i}").TryGetValue(out var value)
                ? value
                : throw new InvalidOperationException();
            if (i >= active)
            {
                professional.Deactivate();
            }

            context.Professionals.Add(professional);
            ids.Add(professional.Id);
        }

        await context.SaveChangesAsync();
        return (connectionString, business.Id, ids);
    }

    private static async Task<bool> IsActiveAsync(string connectionString, Guid professionalId)
    {
        await using var context = NewContext(connectionString);
        return (await context.Professionals.AsNoTracking().SingleAsync(item => item.Id == professionalId)).IsActive;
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
        Assert.Equal(1L, await ScalarAsync(connectionString, "SELECT count(*) FROM catalog.professionals"));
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
            var service = Service.Create(businessId, "Corte", 30, 1000).TryGetValue(out var created)
                ? created
                : throw new InvalidOperationException();
            context.Services.Add(service);
            var professional = await context.Professionals.SingleAsync();
            Assert.True(professional.AssignService(service).IsSuccess);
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
    public async Task Inactive_professionals_do_not_count_toward_the_limit_on_create()
    {
        var (connectionString, businessId, _) = await SeedAsync(49, inactive: 5);

        var first = await AddAsync(connectionString, businessId, "New one");
        var second = await AddAsync(connectionString, businessId, "New two");

        Assert.True(first.IsSuccess);
        Assert.Same(CatalogErrors.ProfessionalLimitReached, second.Exception);
    }

    [Fact]
    public async Task Reactivating_at_the_limit_returns_limit_reached_and_the_row_stays_inactive()
    {
        var (connectionString, businessId, ids) = await SeedAsync(50, inactive: 1);

        var result = await ReactivateAsync(connectionString, businessId, ids[^1]);

        Assert.Same(CatalogErrors.ProfessionalLimitReached, result.Exception);
        Assert.False(await IsActiveAsync(connectionString, ids[^1]));
    }

    [Fact]
    public async Task Reactivating_an_already_active_professional_at_the_limit_succeeds_without_checking_it()
    {
        var (connectionString, businessId, ids) = await SeedAsync(50);

        var result = await ReactivateAsync(connectionString, businessId, ids[0]);

        Assert.True(result.IsSuccess);
        Assert.True(await IsActiveAsync(connectionString, ids[0]));
    }

    [Fact]
    public async Task At_49_active_professionals_a_create_and_a_reactivation_in_parallel_give_exactly_one_success()
    {
        var (connectionString, businessId, ids) = await SeedAsync(49, inactive: 1);
        var inactiveId = ids[^1];

        var create = Task.Run(async () => await AddAsync(connectionString, businessId, "Parallel"));
        var reactivate = Task.Run(() => ReactivateAsync(connectionString, businessId, inactiveId));
        var results = await Task.WhenAll(create, reactivate);

        Assert.Equal(1, results.Count(result => result.IsSuccess));
        var failure = Assert.Single(results, result => !result.IsSuccess);
        Assert.Same(CatalogErrors.ProfessionalLimitReached, failure.Exception);
        Assert.Equal(50L, await ScalarAsync(connectionString, "SELECT count(*) FROM catalog.professionals WHERE is_active"));
    }
}
