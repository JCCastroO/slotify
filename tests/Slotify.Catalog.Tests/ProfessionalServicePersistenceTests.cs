using Microsoft.EntityFrameworkCore;
using Npgsql;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;
using Slotify.Catalog.Infrastructure.Persistence;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class ProfessionalServicePersistenceTests(PostgresFixture postgres)
{
    private static CatalogDbContext NewContext(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<CatalogDbContext>();
        builder.UseCatalogNpgsql(connectionString);
        return new CatalogDbContext(builder.Options);
    }

    private async Task<string> MigratedDatabaseAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        return connectionString;
    }

    private static async Task<Guid> ABusinessAsync(string connectionString, string name)
    {
        var business = Business.Register(Guid.NewGuid(), name, "America/Sao_Paulo").TryGetValue(out var created)
            ? created
            : throw new InvalidOperationException();
        await using var context = NewContext(connectionString);
        new BusinessRepository(context).Add(business);
        Assert.True((await ((ICatalogUnitOfWork)context).SaveChangesAsync(default)).IsSuccess);
        return business.Id;
    }

    private static async Task<Service> AServiceAsync(string connectionString, Guid businessId, string name = "Cut")
    {
        var service = Service.Create(businessId, name, 30, 5000).TryGetValue(out var created) ? created : throw new InvalidOperationException();
        await using var context = NewContext(connectionString);
        new ServiceRepository(context).Add(service);
        Assert.True((await ((ICatalogUnitOfWork)context).SaveChangesAsync(default)).IsSuccess);
        return service;
    }

    private static async Task<Professional> AProfessionalAsync(string connectionString, Guid businessId)
    {
        var professional = Professional.Register(businessId, "Ana").TryGetValue(out var created) ? created : throw new InvalidOperationException();
        await using var context = NewContext(connectionString);
        new ProfessionalRepository(context).Add(professional);
        Assert.True((await ((ICatalogUnitOfWork)context).SaveChangesAsync(default)).IsSuccess);
        return professional;
    }

    private static async Task<Professional> LoadAsync(CatalogDbContext context, Guid id) =>
        await new ProfessionalRepository(context).GetByIdAsync(id, default) ?? throw new InvalidOperationException();

    [Fact]
    public async Task Round_trip_keeps_the_assigned_service_ids()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString, "Acme");
        var professional = await AProfessionalAsync(connectionString, businessId);
        var cut = await AServiceAsync(connectionString, businessId, "Cut");
        var beard = await AServiceAsync(connectionString, businessId, "Beard");

        await using (var context = NewContext(connectionString))
        {
            var loaded = await LoadAsync(context, professional.Id);
            Assert.Empty(loaded.ServiceIds);
            Assert.True(loaded.AssignService(cut).IsSuccess);
            Assert.True(loaded.AssignService(beard).IsSuccess);
            Assert.True((await ((ICatalogUnitOfWork)context).SaveChangesAsync(default)).IsSuccess);
        }

        await using var reading = NewContext(connectionString);
        var reloaded = await LoadAsync(reading, professional.Id);
        Assert.Equal(new[] { cut.Id, beard.Id }.Order(), reloaded.ServiceIds.Order());
        Assert.Equal(businessId, await Scalar<Guid>(connectionString, "SELECT business_id FROM catalog.professional_services LIMIT 1"));
    }

    [Fact]
    public async Task Assigning_twice_in_one_session_writes_one_row()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString, "Acme");
        var professional = await AProfessionalAsync(connectionString, businessId);
        var service = await AServiceAsync(connectionString, businessId);

        await using var context = NewContext(connectionString);
        var loaded = await LoadAsync(context, professional.Id);
        loaded.AssignService(service);
        loaded.AssignService(service);

        Assert.True((await ((ICatalogUnitOfWork)context).SaveChangesAsync(default)).IsSuccess);
        Assert.Equal(1L, await Scalar<long>(connectionString, "SELECT count(*) FROM catalog.professional_services"));
    }

    [Fact]
    public async Task A_concurrent_duplicate_insert_is_translated_into_the_already_assigned_signal()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString, "Acme");
        var professional = await AProfessionalAsync(connectionString, businessId);
        var service = await AServiceAsync(connectionString, businessId);
        await using var first = NewContext(connectionString);
        await using var second = NewContext(connectionString);
        var firstView = await LoadAsync(first, professional.Id);
        var secondView = await LoadAsync(second, professional.Id);
        firstView.AssignService(service);
        secondView.AssignService(service);

        var firstResult = await ((ICatalogUnitOfWork)first).SaveChangesAsync(default);
        var secondResult = await ((ICatalogUnitOfWork)second).SaveChangesAsync(default);

        Assert.True(firstResult.IsSuccess);
        Assert.False(secondResult.IsSuccess);
        Assert.Same(CatalogErrors.ServiceAlreadyAssigned, secondResult.Exception);
        Assert.Equal(1L, await Scalar<long>(connectionString, "SELECT count(*) FROM catalog.professional_services"));
    }

    [Fact]
    public async Task The_composite_foreign_key_rejects_a_raw_insert_mixing_two_businesses()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessA = await ABusinessAsync(connectionString, "A");
        var businessB = await ABusinessAsync(connectionString, "B");
        var professional = await AProfessionalAsync(connectionString, businessA);
        var foreignService = await AServiceAsync(connectionString, businessB);

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => Run(connectionString, Insert(businessA, professional.Id, foreignService.Id)));

        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
        Assert.Equal("fk_professional_services_services", error.ConstraintName);
    }

    [Fact]
    public async Task The_composite_foreign_key_rejects_a_professional_of_another_business()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessA = await ABusinessAsync(connectionString, "A");
        var businessB = await ABusinessAsync(connectionString, "B");
        var professional = await AProfessionalAsync(connectionString, businessA);
        var service = await AServiceAsync(connectionString, businessB);

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => Run(connectionString, Insert(businessB, professional.Id, service.Id)));

        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
        Assert.Equal("fk_professional_services_professionals", error.ConstraintName);
    }

    [Fact]
    public async Task A_raw_duplicate_insert_violates_the_primary_key()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString, "Acme");
        var professional = await AProfessionalAsync(connectionString, businessId);
        var service = await AServiceAsync(connectionString, businessId);
        await Run(connectionString, Insert(businessId, professional.Id, service.Id));

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => Run(connectionString, Insert(businessId, professional.Id, service.Id)));

        Assert.Equal(PostgresErrorCodes.UniqueViolation, error.SqlState);
        Assert.Equal("pk_professional_services", error.ConstraintName);
    }

    [Fact]
    public async Task Deleting_a_professional_cascades_but_deleting_an_assigned_service_is_restricted()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString, "Acme");
        var professional = await AProfessionalAsync(connectionString, businessId);
        var service = await AServiceAsync(connectionString, businessId);
        await Run(connectionString, Insert(businessId, professional.Id, service.Id));

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => Run(connectionString, $"DELETE FROM catalog.services WHERE id = '{service.Id}'"));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);

        await Run(connectionString, $"DELETE FROM catalog.professionals WHERE id = '{professional.Id}'");
        Assert.Equal(0L, await Scalar<long>(connectionString, "SELECT count(*) FROM catalog.professional_services"));
    }

    [Fact]
    public async Task Migration_creates_the_table_keys_and_reverse_lookup_index()
    {
        var connectionString = await MigratedDatabaseAsync();

        Assert.Equal(3L, await Scalar<long>(connectionString,
            "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'catalog' AND table_name = 'professional_services' AND is_nullable = 'NO'"));
        Assert.Equal(1L, await Scalar<long>(connectionString,
            "SELECT count(*) FROM pg_constraint WHERE conrelid = 'catalog.professional_services'::regclass AND conname = 'pk_professional_services' AND contype = 'p'"));
        Assert.Equal(1L, await Scalar<long>(connectionString,
            "SELECT count(*) FROM pg_constraint WHERE conrelid = 'catalog.professional_services'::regclass AND conname = 'fk_professional_services_professionals' AND contype = 'f' AND confdeltype = 'c'"));
        Assert.Equal(1L, await Scalar<long>(connectionString,
            "SELECT count(*) FROM pg_constraint WHERE conrelid = 'catalog.professional_services'::regclass AND conname = 'fk_professional_services_services' AND contype = 'f' AND confdeltype = 'r'"));
        Assert.Equal(1L, await Scalar<long>(connectionString,
            "SELECT count(*) FROM pg_indexes WHERE schemaname = 'catalog' AND tablename = 'professional_services' AND indexname = 'ix_professional_services_business_service' AND indexdef LIKE '%(business_id, service_id)'"));
    }

    private static string Insert(Guid businessId, Guid professionalId, Guid serviceId) =>
        "INSERT INTO catalog.professional_services (business_id, professional_id, service_id) " +
        $"VALUES ('{businessId}', '{professionalId}', '{serviceId}')";

    private static async Task<T> Scalar<T>(string connectionString, string sql) => (T)(await Run(connectionString, sql))!;

    private static async Task<object?> Run(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }
}
