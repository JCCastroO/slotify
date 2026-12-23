using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using OperationResult;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;
using Slotify.Catalog.Infrastructure.Persistence;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class EditServiceConcurrencyTests(PostgresFixture postgres)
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

    private static async Task<Result<EditedService>> EditAsync(
        string connectionString,
        EditService command,
        Func<Task>? afterServiceLoaded = null)
    {
        await using var context = NewContext(connectionString);
        IServiceRepository services = new ServiceRepository(context);
        if (afterServiceLoaded is not null)
        {
            services = new HookedServiceRepository(services, afterServiceLoaded);
        }

        var handler = new EditServiceHandler(
            new BusinessRepository(context),
            services,
            context,
            NewMetrics(),
            NullLogger<EditServiceHandler>.Instance);
        return await handler.Handle(command, default);
    }

    private static async Task<Result<AddedService>> AddAsync(string connectionString, AddService command)
    {
        await using var context = NewContext(connectionString);
        var handler = new AddServiceHandler(
            new BusinessRepository(context),
            new ServiceRepository(context),
            context,
            context,
            NewMetrics(),
            NullLogger<AddServiceHandler>.Instance);
        return await handler.Handle(command, default);
    }

    private async Task<(string ConnectionString, Guid BusinessId, Guid[] ServiceIds)> SeedAsync(params string[] names)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        var business = Business.Register(OwnerId, "Acme", "America/Sao_Paulo").TryGetValue(out var created)
            ? created
            : throw new InvalidOperationException();
        context.Businesses.Add(business);
        var ids = new List<Guid>();
        foreach (var name in names)
        {
            var service = Service.Create(business.Id, name, 30, 1000).TryGetValue(out var value)
                ? value
                : throw new InvalidOperationException();
            context.Services.Add(service);
            ids.Add(service.Id);
        }

        await context.SaveChangesAsync();
        return (connectionString, business.Id, [.. ids]);
    }

    private static async Task DeactivateAsync(string connectionString, Guid serviceId)
    {
        await using var context = NewContext(connectionString);
        var service = await context.Services.SingleAsync(item => item.Id == serviceId);
        service.Deactivate();
        await context.SaveChangesAsync();
    }

    private static async Task<(bool IsActive, string Name, int Duration, int Price)> ReadAsync(string connectionString, Guid serviceId)
    {
        await using var context = NewContext(connectionString);
        var service = await context.Services.AsNoTracking().SingleAsync(item => item.Id == serviceId);
        return (service.IsActive, service.Name.Value, service.Duration.Minutes, service.Price.InCents);
    }

    [Fact]
    public async Task An_edit_persists_the_new_values()
    {
        var (connectionString, businessId, ids) = await SeedAsync("Corte");

        var result = await EditAsync(connectionString, new EditService(OwnerId, businessId, ids[0], "Barba", 45, 7500));

        Assert.True(result.IsSuccess);
        Assert.Equal((true, "Barba", 45, 7500), await ReadAsync(connectionString, ids[0]));
    }

    [Fact]
    public async Task Renaming_to_a_different_casing_of_its_own_name_succeeds()
    {
        var (connectionString, businessId, ids) = await SeedAsync("Corte");

        var result = await EditAsync(connectionString, new EditService(OwnerId, businessId, ids[0], "CORTE", 30, 1000));

        Assert.True(result.IsSuccess);
        Assert.Equal("CORTE", (await ReadAsync(connectionString, ids[0])).Name);
    }

    [Fact]
    public async Task An_edit_concurrent_with_a_deactivation_keeps_is_active_false()
    {
        var (connectionString, businessId, ids) = await SeedAsync("Corte");

        var result = await EditAsync(
            connectionString,
            new EditService(OwnerId, businessId, ids[0], "Barba", 45, 7500),
            () => DeactivateAsync(connectionString, ids[0]));

        Assert.True(result.IsSuccess);
        Assert.Equal((false, "Barba", 45, 7500), await ReadAsync(connectionString, ids[0]));
    }

    [Fact]
    public async Task Two_concurrent_renames_to_the_same_name_give_one_success_and_one_name_taken()
    {
        var (connectionString, businessId, ids) = await SeedAsync("Corte", "Barba");

        var results = await Task.WhenAll(
            Task.Run(() => EditAsync(connectionString, new EditService(OwnerId, businessId, ids[0], "Combo", 30, 1000))),
            Task.Run(() => EditAsync(connectionString, new EditService(OwnerId, businessId, ids[1], "Combo", 30, 1000))));

        Assert.Equal(1, results.Count(result => result.IsSuccess));
        var failure = Assert.Single(results, result => !result.IsSuccess);
        Assert.Same(CatalogErrors.ServiceNameTaken, failure.Exception);
        var names = new[] { (await ReadAsync(connectionString, ids[0])).Name, (await ReadAsync(connectionString, ids[1])).Name };
        Assert.Equal(1, names.Count(name => name == "Combo"));
    }

    [Fact]
    public async Task Renaming_to_the_name_of_an_inactive_service_carries_its_id()
    {
        var (connectionString, businessId, ids) = await SeedAsync("Corte", "Barba");
        await DeactivateAsync(connectionString, ids[0]);

        var result = await EditAsync(connectionString, new EditService(OwnerId, businessId, ids[1], "corte", 30, 1000));

        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal("catalog.conflict.service_name_taken", error.Code);
        Assert.Equal(ids[0], error.Data[CatalogException.ExistingServiceIdDataKey]);
        Assert.Equal("Barba", (await ReadAsync(connectionString, ids[1])).Name);
    }

    [Fact]
    public async Task Renaming_to_the_name_of_an_active_service_carries_no_id()
    {
        var (connectionString, businessId, ids) = await SeedAsync("Corte", "Barba");

        var result = await EditAsync(connectionString, new EditService(OwnerId, businessId, ids[1], "Corte", 30, 1000));

        Assert.Same(CatalogErrors.ServiceNameTaken, result.Exception);
    }

    [Fact]
    public async Task Adding_a_service_with_the_name_of_an_inactive_one_carries_its_id()
    {
        var (connectionString, businessId, ids) = await SeedAsync("Corte");
        await DeactivateAsync(connectionString, ids[0]);

        var result = await AddAsync(connectionString, new AddService(OwnerId, businessId, "Corte", 30, 1000));

        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal("catalog.conflict.service_name_taken", error.Code);
        Assert.Equal(ids[0], error.Data[CatalogException.ExistingServiceIdDataKey]);
    }

    private sealed class HookedServiceRepository(IServiceRepository inner, Func<Task> afterLoaded) : IServiceRepository
    {
        public void Add(Service service) => inner.Add(service);

        public async Task<Service?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
        {
            var service = await inner.GetByIdAsync(id, cancellationToken);
            await afterLoaded();
            return service;
        }

        public Task<IReadOnlyList<Service>> ListByBusinessAsync(Guid businessId, bool? isActive, CancellationToken cancellationToken) =>
            inner.ListByBusinessAsync(businessId, isActive, cancellationToken);

        public Task<int> CountActiveByBusinessAsync(Guid businessId, CancellationToken cancellationToken) =>
            inner.CountActiveByBusinessAsync(businessId, cancellationToken);

        public Task<Service?> FindByNameAsync(Guid businessId, ServiceName name, CancellationToken cancellationToken) =>
            inner.FindByNameAsync(businessId, name, cancellationToken);
    }
}
