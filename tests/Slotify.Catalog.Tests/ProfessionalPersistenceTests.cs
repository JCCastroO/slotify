using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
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
        Assert.Equal(2, await new ProfessionalRepository(context).CountActiveByBusinessAsync(businessId, default));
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
        var list = await repository.ListByBusinessAsync(businessId, null, default);

        Assert.Equal(["Alfa", "Mid", "Mid", "Zeta"], list.Select(professional => professional.Name.Value));
        Assert.Equal(new[] { twinA.Id, twinB.Id }.Order(), list.Skip(1).Take(2).Select(professional => professional.Id));
        Assert.Equal(4, await repository.CountActiveByBusinessAsync(businessId, default));
        Assert.Equal(1, await repository.CountActiveByBusinessAsync(otherId, default));
        Assert.Empty(await repository.ListByBusinessAsync(Guid.NewGuid(), null, default));
        Assert.Equal(0, await repository.CountActiveByBusinessAsync(Guid.NewGuid(), default));
    }

    [Fact]
    public async Task A_rename_is_saved_and_a_stale_edit_does_not_undo_a_deactivation()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString);
        var professional = AProfessional(businessId, "Ana");
        Assert.True((await SaveAsync(connectionString, professional)).IsSuccess);

        await using var editing = NewContext(connectionString);
        var stale = await new ProfessionalRepository(editing).GetByIdAsync(professional.Id, default);
        await using (var deactivating = NewContext(connectionString))
        {
            var loaded = await new ProfessionalRepository(deactivating).GetByIdAsync(professional.Id, default);
            Assert.True(loaded!.Deactivate());
            Assert.True((await ((ICatalogUnitOfWork)deactivating).SaveChangesAsync(default)).IsSuccess);
        }

        Assert.True(stale!.Rename("Ana Souza").IsSuccess);
        Assert.True((await ((ICatalogUnitOfWork)editing).SaveChangesAsync(default)).IsSuccess);

        await using var reload = NewContext(connectionString);
        var final = await new ProfessionalRepository(reload).GetByIdAsync(professional.Id, default);
        Assert.Equal("Ana Souza", final!.Name.Value);
        Assert.False(final.IsActive);
    }

    [Fact]
    public async Task The_active_flag_round_trips()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString);
        var professional = AProfessional(businessId, "Ana");
        Assert.True((await SaveAsync(connectionString, professional)).IsSuccess);
        Assert.Equal("true", await Text(connectionString, "SELECT is_active::text FROM catalog.professionals"));

        await using (var context = NewContext(connectionString))
        {
            var loaded = await new ProfessionalRepository(context).GetByIdAsync(professional.Id, default);
            Assert.True(loaded!.Deactivate());
            Assert.True((await ((ICatalogUnitOfWork)context).SaveChangesAsync(default)).IsSuccess);
        }

        Assert.Equal("false", await Text(connectionString, "SELECT is_active::text FROM catalog.professionals"));

        await using (var context = NewContext(connectionString))
        {
            var loaded = await new ProfessionalRepository(context).GetByIdAsync(professional.Id, default);
            Assert.False(loaded!.IsActive);
            Assert.True(loaded.Reactivate());
            Assert.True((await ((ICatalogUnitOfWork)context).SaveChangesAsync(default)).IsSuccess);
        }

        Assert.Equal("true", await Text(connectionString, "SELECT is_active::text FROM catalog.professionals"));
    }

    [Fact]
    public async Task Two_professionals_still_share_a_name_after_edits()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString);
        var first = AProfessional(businessId, "Ana");
        var second = AProfessional(businessId, "Bia");
        Assert.True((await SaveAsync(connectionString, first, second)).IsSuccess);

        await using var context = NewContext(connectionString);
        var repository = new ProfessionalRepository(context);
        var loadedFirst = await repository.GetByIdAsync(first.Id, default);
        var loadedSecond = await repository.GetByIdAsync(second.Id, default);
        Assert.True(loadedFirst!.Rename("Carla").IsSuccess);
        Assert.True(loadedSecond!.Rename("Carla").IsSuccess);
        Assert.True(loadedSecond.Deactivate());

        Assert.True((await ((ICatalogUnitOfWork)context).SaveChangesAsync(default)).IsSuccess);
        Assert.Equal(2L, await Scalar(connectionString, "SELECT count(*) FROM catalog.professionals WHERE name = 'Carla'"));
    }

    [Fact]
    public async Task Only_active_professionals_are_counted()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString);
        var inactive = AProfessional(businessId, "Ana");
        inactive.Deactivate();
        Assert.True((await SaveAsync(connectionString, inactive, AProfessional(businessId, "Bia"))).IsSuccess);

        await using var context = NewContext(connectionString);
        var repository = new ProfessionalRepository(context);

        Assert.Equal(1, await repository.CountActiveByBusinessAsync(businessId, default));
        Assert.Equal(2, (await repository.ListByBusinessAsync(businessId, null, default)).Count);
    }

    [Fact]
    public async Task A_row_that_existed_before_the_migration_loads_as_active()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using (var context = NewContext(connectionString))
        {
            await context.GetService<IMigrator>().MigrateAsync(LastBeforeIsActive(context));
            await context.Database.CloseConnectionAsync();
        }

        var businessId = Guid.NewGuid();
        await Run(connectionString,
            $"INSERT INTO catalog.businesses (id, owner_id, name, time_zone) VALUES ('{businessId}', '{Guid.NewGuid()}', 'Acme', 'America/Sao_Paulo')");
        var professionalId = Guid.NewGuid();
        await Run(connectionString,
            $"INSERT INTO catalog.professionals (id, business_id, name) VALUES ('{professionalId}', '{businessId}', 'Ana')");

        await using var migrating = NewContext(connectionString);
        await migrating.Database.MigrateAsync();

        var loaded = await new ProfessionalRepository(migrating).GetByIdAsync(professionalId, default);
        Assert.True(loaded!.IsActive);
        Assert.Equal("NO", await Text(connectionString, Column("is_nullable", "is_active")));
        Assert.Equal("true", await Text(connectionString, Column("column_default", "is_active")));
    }

    private static string LastBeforeIsActive(CatalogDbContext context)
    {
        var migrations = context.Database.GetMigrations().ToList();
        return migrations[migrations.FindIndex(id => id.EndsWith("_AddProfessionalIsActive", StringComparison.Ordinal)) - 1];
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
        Assert.Equal(4L, await Scalar(connectionString,
            "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'catalog' AND table_name = 'professionals' AND is_nullable = 'NO'"));
        Assert.Equal(4L, await Scalar(connectionString,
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
