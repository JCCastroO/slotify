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
public class ServicePersistenceTests(PostgresFixture postgres)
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

    private static Service AService(Guid businessId, string name, int duration = 30, int price = 5000) =>
        Service.Create(businessId, name, duration, price).TryGetValue(out var service)
            ? service
            : throw new InvalidOperationException();

    private static ServiceName AName(string value) =>
        ServiceName.Create(value).TryGetValue(out var name) ? name : throw new InvalidOperationException();

    private static async Task<Result> SaveAsync(string connectionString, params Service[] services)
    {
        await using var context = NewContext(connectionString);
        var repository = new ServiceRepository(context);
        foreach (var service in services)
        {
            repository.Add(service);
        }

        return await ((ICatalogUnitOfWork)context).SaveChangesAsync(default);
    }

    [Fact]
    public async Task Round_trip_keeps_every_field_and_the_currency()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString);
        var service = AService(businessId, "  Corte de cabelo ", 45, 7550);

        Assert.True((await SaveAsync(connectionString, service)).IsSuccess);

        await using var context = NewContext(connectionString);
        var repository = new ServiceRepository(context);
        var loaded = await repository.GetByIdAsync(service.Id, default);
        Assert.NotNull(loaded);
        Assert.Equal(businessId, loaded.BusinessId);
        Assert.Equal("Corte de cabelo", loaded.Name.Value);
        Assert.Equal(45, loaded.Duration.Minutes);
        Assert.Equal(7550, loaded.Price.InCents);
        Assert.Equal("BRL", loaded.Price.Currency);
        Assert.Equal("BRL", await Text(connectionString, "SELECT currency FROM catalog.services"));
        Assert.Null(await repository.GetByIdAsync(Guid.NewGuid(), default));
    }

    [Fact]
    public async Task List_is_scoped_to_the_business_and_ordered_by_name_then_id_and_count_matches()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString, "One");
        var otherId = await ABusinessAsync(connectionString, "Two");
        Assert.True((await SaveAsync(
            connectionString,
            AService(businessId, "Zeta"),
            AService(businessId, "Alfa"),
            AService(businessId, "Mid"),
            AService(otherId, "Other"))).IsSuccess);

        await using var context = NewContext(connectionString);
        var repository = new ServiceRepository(context);
        var list = await repository.ListByBusinessAsync(businessId, null, default);

        Assert.Equal(["Alfa", "Mid", "Zeta"], list.Select(service => service.Name.Value));
        Assert.Equal(3, await repository.CountActiveByBusinessAsync(businessId, default));
        Assert.Equal(1, await repository.CountActiveByBusinessAsync(otherId, default));
        Assert.Empty(await repository.ListByBusinessAsync(Guid.NewGuid(), null, default));
        Assert.Equal(0, await repository.CountActiveByBusinessAsync(Guid.NewGuid(), default));
    }

    [Fact]
    public async Task The_repository_never_saves()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString);
        await using var context = NewContext(connectionString);

        new ServiceRepository(context).Add(AService(businessId, "Corte"));

        Assert.Equal(0L, await Scalar(connectionString, "SELECT count(*) FROM catalog.services"));
    }

    [Fact]
    public async Task A_case_only_duplicate_in_one_business_gives_service_name_taken_and_clears_the_tracker()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString);
        Assert.True((await SaveAsync(connectionString, AService(businessId, "Corte"))).IsSuccess);
        await using var context = NewContext(connectionString);
        new ServiceRepository(context).Add(AService(businessId, "CORTE"));

        var result = await ((ICatalogUnitOfWork)context).SaveChangesAsync(default);

        Assert.False(result.IsSuccess);
        Assert.Equal("catalog.conflict.service_name_taken", Assert.IsType<CatalogException>(result.Exception).Code);
        Assert.Empty(context.ChangeTracker.Entries());
    }

    [Fact]
    public async Task The_same_name_in_another_business_is_allowed()
    {
        var connectionString = await MigratedDatabaseAsync();
        var first = await ABusinessAsync(connectionString, "One");
        var second = await ABusinessAsync(connectionString, "Two");

        Assert.True((await SaveAsync(connectionString, AService(first, "Corte"))).IsSuccess);
        Assert.True((await SaveAsync(connectionString, AService(second, "Corte"))).IsSuccess);
    }

    [Fact]
    public async Task An_edit_is_saved()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString);
        var service = AService(businessId, "Corte");
        Assert.True((await SaveAsync(connectionString, service)).IsSuccess);

        await using (var context = NewContext(connectionString))
        {
            var loaded = await new ServiceRepository(context).GetByIdAsync(service.Id, default);
            Assert.True(loaded!.Update("Barba", 60, 9000).IsSuccess);
            Assert.True((await ((ICatalogUnitOfWork)context).SaveChangesAsync(default)).IsSuccess);
        }

        await using var reload = NewContext(connectionString);
        var edited = await new ServiceRepository(reload).GetByIdAsync(service.Id, default);
        Assert.Equal("Barba", edited!.Name.Value);
        Assert.Equal(60, edited.Duration.Minutes);
        Assert.Equal(9000, edited.Price.InCents);
        Assert.True(edited.IsActive);
    }

    [Fact]
    public async Task The_active_flag_round_trips_and_a_stale_edit_does_not_undo_a_deactivation()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString);
        var service = AService(businessId, "Corte");
        Assert.True((await SaveAsync(connectionString, service)).IsSuccess);

        await using var editing = NewContext(connectionString);
        var stale = await new ServiceRepository(editing).GetByIdAsync(service.Id, default);
        await using (var deactivating = NewContext(connectionString))
        {
            var loaded = await new ServiceRepository(deactivating).GetByIdAsync(service.Id, default);
            Assert.True(loaded!.Deactivate());
            Assert.True((await ((ICatalogUnitOfWork)deactivating).SaveChangesAsync(default)).IsSuccess);
        }

        Assert.True(stale!.Update("Barba", 60, 9000).IsSuccess);
        Assert.True((await ((ICatalogUnitOfWork)editing).SaveChangesAsync(default)).IsSuccess);

        await using var reload = NewContext(connectionString);
        var final = await new ServiceRepository(reload).GetByIdAsync(service.Id, default);
        Assert.False(final!.IsActive);
        Assert.Equal("Barba", final.Name.Value);

        Assert.True(final.Reactivate());
        Assert.True((await ((ICatalogUnitOfWork)reload).SaveChangesAsync(default)).IsSuccess);
        Assert.Equal("true", await Text(connectionString, "SELECT is_active::text FROM catalog.services"));
    }

    [Fact]
    public async Task Renaming_to_a_name_used_by_an_inactive_service_gives_service_name_taken()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString);
        var inactive = AService(businessId, "Corte");
        inactive.Deactivate();
        var other = AService(businessId, "Barba");
        Assert.True((await SaveAsync(connectionString, inactive, other)).IsSuccess);

        await using var context = NewContext(connectionString);
        var loaded = await new ServiceRepository(context).GetByIdAsync(other.Id, default);
        Assert.True(loaded!.Update("CORTE", 30, 5000).IsSuccess);
        var result = await ((ICatalogUnitOfWork)context).SaveChangesAsync(default);

        Assert.False(result.IsSuccess);
        Assert.Equal("catalog.conflict.service_name_taken", Assert.IsType<CatalogException>(result.Exception).Code);
        Assert.Empty(context.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Only_active_services_are_counted()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString);
        var inactive = AService(businessId, "Corte");
        inactive.Deactivate();
        Assert.True((await SaveAsync(connectionString, inactive, AService(businessId, "Barba"))).IsSuccess);

        await using var context = NewContext(connectionString);
        var repository = new ServiceRepository(context);

        Assert.Equal(1, await repository.CountActiveByBusinessAsync(businessId, default));
        Assert.Equal(2, (await repository.ListByBusinessAsync(businessId, null, default)).Count);
    }

    [Fact]
    public async Task FindByName_is_case_insensitive_covers_inactive_and_is_scoped_to_the_business()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString, "One");
        var otherId = await ABusinessAsync(connectionString, "Two");
        var inactive = AService(businessId, "Corte");
        inactive.Deactivate();
        Assert.True((await SaveAsync(connectionString, inactive)).IsSuccess);

        await using var context = NewContext(connectionString);
        var repository = new ServiceRepository(context);
        var name = AName("cORTE");

        Assert.Equal(inactive.Id, (await repository.FindByNameAsync(businessId, name, default))!.Id);
        Assert.Null(await repository.FindByNameAsync(otherId, name, default));
        Assert.Null(await repository.FindByNameAsync(businessId, AName("Barba"), default));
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
        var serviceId = Guid.NewGuid();
        await Run(connectionString,
            "INSERT INTO catalog.services (id, business_id, name, duration_minutes, price_in_cents, currency) " +
            $"VALUES ('{serviceId}', '{businessId}', 'Corte', 30, 100, 'BRL')");

        await using var migrating = NewContext(connectionString);
        await migrating.Database.MigrateAsync();

        var loaded = await new ServiceRepository(migrating).GetByIdAsync(serviceId, default);
        Assert.True(loaded!.IsActive);
        Assert.Equal("true", await Text(connectionString, "SELECT is_active::text FROM catalog.services"));
        Assert.Equal("NO", await Text(connectionString, Column("is_nullable", "is_active")));
        Assert.Equal("true", await Text(connectionString, Column("column_default", "is_active")));
    }

    private static string LastBeforeIsActive(CatalogDbContext context)
    {
        var migrations = context.Database.GetMigrations().ToList();
        return migrations[migrations.FindIndex(id => id.EndsWith("_AddServiceIsActive", StringComparison.Ordinal)) - 1];
    }

    [Fact]
    public async Task Migration_creates_the_columns_constraints_and_indexes()
    {
        var connectionString = await MigratedDatabaseAsync();

        Assert.Equal("citext", await Text(connectionString, Column("udt_name", "name")));
        Assert.Equal("bpchar", await Text(connectionString, Column("udt_name", "currency")));
        Assert.Equal(3L, await Scalar(connectionString, Column("character_maximum_length", "currency")));
        Assert.Equal(7L, await Scalar(connectionString,
            "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'catalog' AND table_name = 'services' AND is_nullable = 'NO'"));
        Assert.Equal(1L, await Scalar(connectionString,
            "SELECT count(*) FROM pg_constraint WHERE conrelid = 'catalog.services'::regclass AND conname = 'fk_services_businesses' AND contype = 'f' AND confdeltype = 'r'"));
        Assert.Equal(1L, await Scalar(connectionString,
            "SELECT count(*) FROM pg_constraint WHERE conrelid = 'catalog.services'::regclass AND conname = 'ak_services_business_id' AND contype = 'u'"));
        Assert.Equal(4L, await Scalar(connectionString,
            "SELECT count(*) FROM pg_constraint WHERE conrelid = 'catalog.services'::regclass AND contype = 'c' " +
            "AND conname IN ('ck_services_name_length', 'ck_services_duration', 'ck_services_price', 'ck_services_currency')"));
        Assert.Equal(1L, await Scalar(connectionString,
            "SELECT count(*) FROM pg_indexes WHERE schemaname = 'catalog' AND tablename = 'services' AND indexname = 'ux_services_business_name' " +
            "AND indexdef LIKE 'CREATE UNIQUE%' AND indexdef LIKE '%(business_id, name)'"));
        Assert.Equal(3L, await Scalar(connectionString,
            "SELECT count(*) FROM pg_indexes WHERE schemaname = 'catalog' AND tablename = 'services'"));
    }

    [Theory]
    [InlineData("ck_services_name_length", "''", 30, 100, "'BRL'")]
    [InlineData("ck_services_duration", "'Corte'", 7, 100, "'BRL'")]
    [InlineData("ck_services_duration", "'Corte'", 485, 100, "'BRL'")]
    [InlineData("ck_services_price", "'Corte'", 30, -1, "'BRL'")]
    [InlineData("ck_services_price", "'Corte'", 30, 10000001, "'BRL'")]
    [InlineData("ck_services_currency", "'Corte'", 30, 100, "'USD'")]
    public async Task Each_check_constraint_rejects_a_raw_insert(string constraint, string name, int duration, int price, string currency)
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString);

        var error = await Assert.ThrowsAsync<PostgresException>(() => Insert(connectionString, businessId, name, duration, price, currency));

        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Equal(constraint, error.ConstraintName);
    }

    [Fact]
    public async Task A_name_of_101_characters_is_rejected_by_the_check_constraint()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString);

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => Insert(connectionString, businessId, $"'{new string('a', 101)}'", 30, 100, "'BRL'"));

        Assert.Equal("ck_services_name_length", error.ConstraintName);
    }

    [Fact]
    public async Task The_foreign_key_rejects_an_unknown_business_and_the_error_is_not_translated()
    {
        var connectionString = await MigratedDatabaseAsync();

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => Insert(connectionString, Guid.NewGuid(), "'Corte'", 30, 100, "'BRL'"));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
        Assert.Equal("fk_services_businesses", error.ConstraintName);

        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(connectionString, AService(Guid.NewGuid(), "Corte")));
    }

    [Fact]
    public async Task The_foreign_key_restricts_deleting_a_business_with_services()
    {
        var connectionString = await MigratedDatabaseAsync();
        var businessId = await ABusinessAsync(connectionString);
        Assert.True((await SaveAsync(connectionString, AService(businessId, "Corte"))).IsSuccess);

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => Run(connectionString, $"DELETE FROM catalog.businesses WHERE id = '{businessId}'"));

        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
    }

    [Fact]
    public async Task Down_drops_the_services_table_and_keeps_the_citext_extension()
    {
        var connectionString = await MigratedDatabaseAsync();
        await using var context = NewContext(connectionString);

        await context.GetService<IMigrator>().MigrateAsync("InitialCreate");
        await context.Database.CloseConnectionAsync();

        Assert.Equal(0L, await Scalar(connectionString,
            "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'catalog' AND table_name = 'services'"));
        Assert.Equal(0L, await Scalar(connectionString,
            "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'catalog' AND table_name = 'businesses'"));
        Assert.Equal(1L, await Scalar(connectionString, "SELECT count(*) FROM pg_extension WHERE extname = 'citext'"));
    }

    [Fact]
    public async Task Down_of_add_services_alone_keeps_the_businesses_table_and_citext()
    {
        var connectionString = await MigratedDatabaseAsync();
        await using var context = NewContext(connectionString);

        await context.GetService<IMigrator>().MigrateAsync(LastBeforeServices(context));
        await context.Database.CloseConnectionAsync();

        Assert.Equal(0L, await Scalar(connectionString,
            "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'catalog' AND table_name = 'services'"));
        Assert.Equal(1L, await Scalar(connectionString,
            "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'catalog' AND table_name = 'businesses'"));
        Assert.Equal(1L, await Scalar(connectionString, "SELECT count(*) FROM pg_extension WHERE extname = 'citext'"));
    }

    private static string LastBeforeServices(CatalogDbContext context)
    {
        var migrations = context.Database.GetMigrations().ToList();
        return migrations[migrations.FindIndex(id => id.EndsWith("_AddServices", StringComparison.Ordinal)) - 1];
    }

    private static string Column(string field, string column) =>
        $"SELECT {field} FROM information_schema.columns WHERE table_schema = 'catalog' AND table_name = 'services' AND column_name = '{column}'";

    private static Task Insert(string connectionString, Guid businessId, string nameLiteral, int duration, int price, string currencyLiteral) =>
        Run(connectionString,
            "INSERT INTO catalog.services (id, business_id, name, duration_minutes, price_in_cents, currency) " +
            $"VALUES ('{Guid.NewGuid()}', '{businessId}', {nameLiteral}, {duration}, {price}, {currencyLiteral})");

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
