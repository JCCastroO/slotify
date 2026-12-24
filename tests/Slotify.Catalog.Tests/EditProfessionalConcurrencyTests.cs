using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using OperationResult;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;
using Slotify.Catalog.Infrastructure.Persistence;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class EditProfessionalConcurrencyTests(PostgresFixture postgres)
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

    private static async Task<Result<EditedProfessional>> EditAsync(
        string connectionString,
        EditProfessional command,
        Func<Task>? afterProfessionalLoaded = null)
    {
        await using var context = NewContext(connectionString);
        IProfessionalRepository professionals = new ProfessionalRepository(context);
        if (afterProfessionalLoaded is not null)
        {
            professionals = new HookedProfessionalRepository(professionals, afterProfessionalLoaded);
        }

        var handler = new EditProfessionalHandler(
            new BusinessRepository(context),
            professionals,
            context,
            NewMetrics(),
            NullLogger<EditProfessionalHandler>.Instance);
        return await handler.Handle(command, default);
    }

    private async Task<(string ConnectionString, Guid BusinessId, Guid ProfessionalId)> SeedAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        var business = Business.Register(OwnerId, "Acme", "America/Sao_Paulo").TryGetValue(out var created)
            ? created
            : throw new InvalidOperationException();
        context.Businesses.Add(business);
        var professional = Professional.Register(business.Id, "Ana").TryGetValue(out var value)
            ? value
            : throw new InvalidOperationException();
        context.Professionals.Add(professional);
        await context.SaveChangesAsync();
        return (connectionString, business.Id, professional.Id);
    }

    private static async Task DeactivateAsync(string connectionString, Guid professionalId)
    {
        await using var context = NewContext(connectionString);
        var professional = await context.Professionals.SingleAsync(item => item.Id == professionalId);
        professional.Deactivate();
        await context.SaveChangesAsync();
    }

    private static async Task<(bool IsActive, string Name)> ReadAsync(string connectionString, Guid professionalId)
    {
        await using var context = NewContext(connectionString);
        var professional = await context.Professionals.AsNoTracking().SingleAsync(item => item.Id == professionalId);
        return (professional.IsActive, professional.Name.Value);
    }

    [Fact]
    public async Task A_rename_persists_the_new_name()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();

        var result = await EditAsync(connectionString, new EditProfessional(OwnerId, businessId, professionalId, "Bia"));

        Assert.True(result.IsSuccess);
        Assert.Equal((true, "Bia"), await ReadAsync(connectionString, professionalId));
    }

    [Fact]
    public async Task A_rename_concurrent_with_a_deactivation_keeps_is_active_false()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();

        var result = await EditAsync(
            connectionString,
            new EditProfessional(OwnerId, businessId, professionalId, "Bia"),
            () => DeactivateAsync(connectionString, professionalId));

        Assert.True(result.IsSuccess);
        Assert.Equal((false, "Bia"), await ReadAsync(connectionString, professionalId));
    }

    private sealed class HookedProfessionalRepository(IProfessionalRepository inner, Func<Task> afterLoaded) : IProfessionalRepository
    {
        public void Add(Professional professional) => inner.Add(professional);

        public async Task<Professional?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
        {
            var professional = await inner.GetByIdAsync(id, cancellationToken);
            await afterLoaded();
            return professional;
        }

        public Task<Professional?> GetForUpdateAsync(Guid businessId, Guid professionalId, CancellationToken cancellationToken) =>
            inner.GetForUpdateAsync(businessId, professionalId, cancellationToken);

        public Task<IReadOnlyList<Professional>> ListByBusinessAsync(Guid businessId, bool? isActive, CancellationToken cancellationToken) =>
            inner.ListByBusinessAsync(businessId, isActive, cancellationToken);

        public Task<int> CountActiveByBusinessAsync(Guid businessId, CancellationToken cancellationToken) =>
            inner.CountActiveByBusinessAsync(businessId, cancellationToken);
    }
}
