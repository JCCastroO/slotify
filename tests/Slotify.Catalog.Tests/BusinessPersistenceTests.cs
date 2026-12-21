using Microsoft.EntityFrameworkCore;
using Npgsql;
using OperationResult;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;
using Slotify.Catalog.Infrastructure.Persistence;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class BusinessPersistenceTests(PostgresFixture postgres)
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

    private static Business ABusiness(Guid ownerId, string name, string timeZone = "America/Sao_Paulo") =>
        Business.Register(ownerId, name, timeZone).TryGetValue(out var business)
            ? business
            : throw new InvalidOperationException();

    private static async Task<Result> SaveAsync(string connectionString, Business business)
    {
        await using var context = NewContext(connectionString);
        new BusinessRepository(context).Add(business);
        return await ((ICatalogUnitOfWork)context).SaveChangesAsync(default);
    }

    [Fact]
    public async Task Migration_creates_the_extension_table_constraint_and_index_and_nothing_in_public()
    {
        var connectionString = await MigratedDatabaseAsync();

        Assert.Equal(1L, await Scalar(connectionString, "SELECT count(*) FROM pg_extension WHERE extname = 'citext'"));
        Assert.Equal("public", await Text(connectionString,
            "SELECT n.nspname FROM pg_extension e JOIN pg_namespace n ON n.oid = e.extnamespace WHERE e.extname = 'citext'"));
        Assert.Equal(1L, await Scalar(connectionString,
            "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'catalog' AND table_name = 'businesses'"));
        Assert.Equal(4L, await Scalar(connectionString,
            "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'catalog' AND table_name = 'businesses' AND is_nullable = 'NO'"));
        Assert.Equal("citext", await Text(connectionString,
            "SELECT udt_name FROM information_schema.columns WHERE table_schema = 'catalog' AND table_name = 'businesses' AND column_name = 'name'"));
        Assert.Equal(1L, await Scalar(connectionString,
            "SELECT count(*) FROM pg_constraint WHERE conrelid = 'catalog.businesses'::regclass AND contype = 'p' AND conname = 'pk_businesses'"));
        Assert.Equal(0L, await Scalar(connectionString,
            "SELECT count(*) FROM pg_constraint WHERE conrelid = 'catalog.businesses'::regclass AND contype = 'f'"));
        Assert.Equal(1L, await Scalar(connectionString,
            "SELECT count(*) FROM pg_constraint WHERE conrelid = 'catalog.businesses'::regclass AND contype = 'c' AND conname = 'ck_businesses_name_length'"));
        Assert.Equal(1L, await Scalar(connectionString,
            "SELECT count(*) FROM pg_indexes WHERE schemaname = 'catalog' AND tablename = 'businesses' AND indexname = 'ux_businesses_owner_name' " +
            "AND indexdef LIKE 'CREATE UNIQUE%' AND indexdef LIKE '%(owner_id, name)'"));
        Assert.Equal(2L, await Scalar(connectionString,
            "SELECT count(*) FROM pg_indexes WHERE schemaname = 'catalog' AND tablename = 'businesses'"));
        Assert.Equal(0L, await Scalar(connectionString,
            "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public'"));
    }

    [Fact]
    public async Task Round_trip_keeps_the_name_and_time_zone_unchanged()
    {
        var connectionString = await MigratedDatabaseAsync();
        var business = ABusiness(Guid.NewGuid(), "  Barbearia do Zé ", "America/Sao_Paulo");

        Assert.True((await SaveAsync(connectionString, business)).IsSuccess);

        await using var context = NewContext(connectionString);
        var loaded = await new BusinessRepository(context).GetByIdAsync(business.Id, default);
        Assert.NotNull(loaded);
        Assert.Equal(business.OwnerId, loaded.OwnerId);
        Assert.Equal("Barbearia do Zé", loaded.Name.Value);
        Assert.Equal("America/Sao_Paulo", loaded.TimeZone.Value);
        Assert.Null(await new BusinessRepository(context).GetByIdAsync(Guid.NewGuid(), default));
    }

    [Fact]
    public async Task Twenty_parallel_inserts_of_the_same_name_give_one_success_and_nineteen_conflicts()
    {
        var connectionString = await MigratedDatabaseAsync();
        var ownerId = Guid.NewGuid();

        var results = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(_ => Task.Run(() => SaveAsync(connectionString, ABusiness(ownerId, "Acme")))));

        Assert.Equal(1, results.Count(result => result.IsSuccess));
        Assert.Equal(19, results.Count(result => IsNameTaken(result)));
        Assert.Equal(1L, await Scalar(connectionString, "SELECT count(*) FROM catalog.businesses"));
    }

    [Fact]
    public async Task The_same_name_with_different_casing_for_one_owner_is_a_conflict()
    {
        var connectionString = await MigratedDatabaseAsync();
        var ownerId = Guid.NewGuid();

        Assert.True((await SaveAsync(connectionString, ABusiness(ownerId, "Acme"))).IsSuccess);

        Assert.True(IsNameTaken(await SaveAsync(connectionString, ABusiness(ownerId, "ACME"))));
    }

    [Fact]
    public async Task A_name_with_trailing_space_registered_first_conflicts_with_the_trimmed_name()
    {
        var connectionString = await MigratedDatabaseAsync();
        var ownerId = Guid.NewGuid();

        Assert.True((await SaveAsync(connectionString, ABusiness(ownerId, "Acme "))).IsSuccess);

        Assert.True(IsNameTaken(await SaveAsync(connectionString, ABusiness(ownerId, "Acme"))));
    }

    [Fact]
    public async Task The_same_name_for_two_owners_succeeds()
    {
        var connectionString = await MigratedDatabaseAsync();

        Assert.True((await SaveAsync(connectionString, ABusiness(Guid.NewGuid(), "Acme"))).IsSuccess);
        Assert.True((await SaveAsync(connectionString, ABusiness(Guid.NewGuid(), "Acme"))).IsSuccess);
    }

    [Fact]
    public async Task A_conflict_clears_the_change_tracker()
    {
        var connectionString = await MigratedDatabaseAsync();
        var ownerId = Guid.NewGuid();
        Assert.True((await SaveAsync(connectionString, ABusiness(ownerId, "Acme"))).IsSuccess);
        await using var context = NewContext(connectionString);
        new BusinessRepository(context).Add(ABusiness(ownerId, "acme"));

        var result = await ((ICatalogUnitOfWork)context).SaveChangesAsync(default);

        Assert.True(IsNameTaken(result));
        Assert.Empty(context.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Other_database_errors_propagate()
    {
        var connectionString = await MigratedDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.ExecuteSqlRawAsync("ALTER TABLE catalog.businesses RENAME TO businesses_gone");
        new BusinessRepository(context).Add(ABusiness(Guid.NewGuid(), "Acme"));

        await Assert.ThrowsAsync<DbUpdateException>(() => ((ICatalogUnitOfWork)context).SaveChangesAsync(default));
    }

    [Fact]
    public async Task Check_constraint_rejects_a_name_of_101_characters()
    {
        var connectionString = await MigratedDatabaseAsync();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "INSERT INTO catalog.businesses (id, owner_id, name, time_zone) VALUES (@id, @owner, @name, 'UTC')", connection);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("owner", Guid.NewGuid());
        command.Parameters.AddWithValue("name", new string('a', 101));

        var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());

        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Equal("ck_businesses_name_length", error.ConstraintName);
    }

    private static bool IsNameTaken(Result result) =>
        !result.IsSuccess && result.Exception is CatalogException { Code: "catalog.conflict.business_name_taken" };

    private static async Task<long> Scalar(string connectionString, string sql) => (long)(await Run(connectionString, sql))!;

    private static async Task<string?> Text(string connectionString, string sql) => (string?)await Run(connectionString, sql);

    private static async Task<object?> Run(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }
}
