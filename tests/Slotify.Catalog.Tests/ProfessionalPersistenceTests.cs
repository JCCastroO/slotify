using Microsoft.EntityFrameworkCore;
using Npgsql;
using OperationResult;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;
using Slotify.Catalog.Infrastructure.Persistence;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class ProfessionalPersistenceTests(PostgresFixture postgres)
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

    private static async Task<Guid> ABusinessAsync(string connectionString, string name = "Acme")
    {
        var business = Business.Register(Guid.NewGuid(), name, "America/Sao_Paulo").TryGetValue(out var created)
            ? created
            : throw new InvalidOperationException();
        await using var context = NewContext(connectionString);
        new BusinessRepository(context).Add(business);
        Assert.True((await ((ICatalogUnitOfWork)context).SaveChangesAsync(default)).IsSuccess);
        return business.Id;
    }

    private static Professional AProfessional(Guid businessId, string name) =>
        Professional.Register(businessId, name).TryGetValue(out var professional)
            ? professional
            : throw new InvalidOperationException();

    private static async Task<Result> SaveAsync(string connectionString, params Professional[] professionals)
    {
        await using var context = NewContext(connectionString);
        var repository = new ProfessionalRepository(context);
        foreach (var professional in professionals)
        {
            repository.Add(professional);
        }

        return await ((ICatalogUnitOfWork)context).SaveChangesAsync(default);
    }

    [Fact]
    public async Task Round_trip_keeps_every_field()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString);
        var professional = AProfessional(businessId, "  Ana Silva ");

        Assert.True((await SaveAsync(connectionString, professional)).IsSuccess);

        await using var context = NewContext(connectionString);
        var repository = new ProfessionalRepository(context);
        var loaded = await repository.GetByIdAsync(professional.Id, default);
        Assert.NotNull(loaded);
        Assert.Equal(businessId, loaded.BusinessId);
        Assert.Equal("Ana Silva", loaded.Name.Value);
        Assert.Null(await repository.GetByIdAsync(Guid.NewGuid(), default));
    }

    [Fact]
    public async Task Two_professionals_with_the_same_name_can_live_in_one_business()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString);

        Assert.True((await SaveAsync(
            connectionString,
            AProfessional(businessId, "Ana Silva"),
            AProfessional(businessId, "Ana Silva"))).IsSuccess);

        await using var context = NewContext(connectionString);
        Assert.Equal(2, await new ProfessionalRepository(context).CountByBusinessAsync(businessId, default));
    }

    [Fact]
    public async Task List_is_scoped_to_the_business_and_ordered_by_name_then_id_and_count_matches()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString, "One");
        var otherId = await ABusinessAsync(connectionString, "Two");
        var twinA = AProfessional(businessId, "Mid");
        var twinB = AProfessional(businessId, "Mid");
        Assert.True((await SaveAsync(
            connectionString,
            AProfessional(businessId, "Zeta"),
            twinB,
            AProfessional(businessId, "Alfa"),
            twinA,
            AProfessional(otherId, "Other"))).IsSuccess);

        await using var context = NewContext(connectionString);
        var repository = new ProfessionalRepository(context);
        var list = await repository.ListByBusinessAsync(businessId, default);

        Assert.Equal(["Alfa", "Mid", "Mid", "Zeta"], list.Select(professional => professional.Name.Value));
        Assert.Equal(new[] { twinA.Id, twinB.Id }.Order(), list.Skip(1).Take(2).Select(professional => professional.Id));
        Assert.Equal(4, await repository.CountByBusinessAsync(businessId, default));
        Assert.Equal(1, await repository.CountByBusinessAsync(otherId, default));
        Assert.Empty(await repository.ListByBusinessAsync(Guid.NewGuid(), default));
        Assert.Equal(0, await repository.CountByBusinessAsync(Guid.NewGuid(), default));
    }

    [Fact]
    public async Task The_repository_never_saves()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString);
        await using var context = NewContext(connectionString);

        new ProfessionalRepository(context).Add(AProfessional(businessId, "Ana"));

        Assert.Equal(0L, await Scalar(connectionString, "SELECT count(*) FROM catalog.professionals"));
    }

    [Fact]
    public async Task Migration_creates_the_table_without_user_id_or_name_index()
    {
        var connectionString = await MigratedDatabaseAsync();

        Assert.Equal("text", await Text(connectionString, Column("data_type", "name")));
        Assert.Equal(3L, await Scalar(connectionString,
            "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'catalog' AND table_name = 'professionals' AND is_nullable = 'NO'"));
        Assert.Equal(3L, await Scalar(connectionString,
            "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'catalog' AND table_name = 'professionals'"));
        Assert.Equal(1L, await Scalar(connectionString,
            "SELECT count(*) FROM pg_constraint WHERE conrelid = 'catalog.professionals'::regclass AND conname = 'fk_professionals_businesses' AND contype = 'f' AND confdeltype = 'r'"));
        Assert.Equal(1L, await Scalar(connectionString,
            "SELECT count(*) FROM pg_constraint WHERE conrelid = 'catalog.professionals'::regclass AND conname = 'ak_professionals_business_id' AND contype = 'u'"));
        Assert.Equal(2L, await Scalar(connectionString,
            "SELECT count(*) FROM pg_indexes WHERE schemaname = 'catalog' AND tablename = 'professionals'"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(ProfessionalName.MaxLength + 1)]
    public async Task The_check_constraint_rejects_a_raw_insert_with_an_empty_or_101_character_name(int length)
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString);

        var error = await Assert.ThrowsAsync<PostgresException>(() => Insert(connectionString, businessId, $"'{new string('a', length)}'"));

        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Equal("ck_professionals_name_length", error.ConstraintName);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(ProfessionalName.MaxLength)]
    public async Task The_check_constraint_accepts_a_raw_insert_at_the_length_bounds(int length)
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString);

        await Insert(connectionString, businessId, $"'{new string('a', length)}'");

        Assert.Equal(1L, await Scalar(connectionString, "SELECT count(*) FROM catalog.professionals"));
    }

    [Fact]
    public async Task The_foreign_key_rejects_an_unknown_business()
    {
        var connectionString = await MigratedDatabaseAsync();

        var error = await Assert.ThrowsAsync<PostgresException>(() => Insert(connectionString, Guid.NewGuid(), "'Ana'"));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
        Assert.Equal("fk_professionals_businesses", error.ConstraintName);

        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(connectionString, AProfessional(Guid.NewGuid(), "Ana")));
    }

    [Fact]
    public async Task The_foreign_key_restricts_deleting_a_business_with_professionals()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString);
        Assert.True((await SaveAsync(connectionString, AProfessional(businessId, "Ana"))).IsSuccess);

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => Run(connectionString, $"DELETE FROM catalog.businesses WHERE id = '{businessId}'"));

        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
    }

    private static string Column(string field, string column) =>
        $"SELECT {field} FROM information_schema.columns WHERE table_schema = 'catalog' AND table_name = 'professionals' AND column_name = '{column}'";

    private static Task Insert(string connectionString, Guid businessId, string nameLiteral) =>
        Run(connectionString,
            "INSERT INTO catalog.professionals (id, business_id, name) " +
            $"VALUES ('{Guid.NewGuid()}', '{businessId}', {nameLiteral})");

    private static async Task<long> Scalar(string connectionString, string sql) => Convert.ToInt64((await Run(connectionString, sql))!);

    private static async Task<string?> Text(string connectionString, string sql) => (string?)await Run(connectionString, sql);

    private static async Task<object?> Run(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }
}
