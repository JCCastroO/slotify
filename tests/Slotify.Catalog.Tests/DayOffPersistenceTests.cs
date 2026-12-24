using Microsoft.EntityFrameworkCore;
using Npgsql;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;
using Slotify.Catalog.Infrastructure.Persistence;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class DayOffPersistenceTests(PostgresFixture postgres)
{
    private static readonly DateOnly Jan1 = new(2027, 1, 1);

    private static CatalogDbContext NewContext(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<CatalogDbContext>();
        builder.UseCatalogNpgsql(connectionString);
        return new CatalogDbContext(builder.Options);
    }

    private async Task<(string ConnectionString, Guid BusinessId, Guid ProfessionalId)> SeedAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        var business = Business.Register(Guid.NewGuid(), "Acme", "America/Sao_Paulo").TryGetValue(out var b) ? b : throw new InvalidOperationException();
        var professional = Professional.Register(business.Id, "Ana").TryGetValue(out var p) ? p : throw new InvalidOperationException();
        context.Businesses.Add(business);
        context.Professionals.Add(professional);
        await context.SaveChangesAsync();
        return (connectionString, business.Id, professional.Id);
    }

    private static DateOnly Day(int day) => Jan1.AddDays(day - 1);

    private static async Task<OperationResult.Result> SaveAsync(string connectionString, Guid businessId, Guid professionalId, int start, int end)
    {
        await using var context = NewContext(connectionString);
        var dayOff = DayOff.Create(businessId, professionalId, Day(start), Day(end)).TryGetValue(out var d) ? d : throw new InvalidOperationException();
        new DayOffRepository(context).Add(dayOff);
        return await ((ICatalogUnitOfWork)context).SaveChangesAsync(default);
    }

    private static Task InsertRaw(string connectionString, Guid businessId, Guid professionalId, DateOnly start, DateOnly end) =>
        Run(
            connectionString,
            "INSERT INTO catalog.days_off (id, business_id, professional_id, start_date, end_date) " +
            $"VALUES ('{Guid.NewGuid()}', '{businessId}', '{professionalId}', '{start:yyyy-MM-dd}', '{end:yyyy-MM-dd}')");

    [Fact]
    public async Task The_migration_creates_btree_gist_in_public_and_the_exclusion_constraint()
    {
        var (connectionString, _, _) = await SeedAsync();

        Assert.Equal(1L, await Scalar<long>(
            connectionString,
            "SELECT count(*) FROM pg_extension e JOIN pg_namespace n ON n.oid = e.extnamespace WHERE e.extname = 'btree_gist' AND n.nspname = 'public'"));
        Assert.Equal(1L, await Scalar<long>(
            connectionString,
            "SELECT count(*) FROM pg_constraint WHERE conname = 'ex_days_off_no_overlap' AND contype = 'x'"));
    }

    [Fact]
    public async Task A_raw_overlapping_insert_fails_with_an_exclusion_violation()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();
        await InsertRaw(connectionString, businessId, professionalId, Day(1), Day(10));

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => InsertRaw(connectionString, businessId, professionalId, Day(5), Day(15)));

        Assert.Equal(PostgresErrorCodes.ExclusionViolation, error.SqlState);
        Assert.Equal("ex_days_off_no_overlap", error.ConstraintName);
    }

    [Fact]
    public async Task The_unit_of_work_maps_an_overlap_to_the_day_off_overlap_conflict()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();
        Assert.True((await SaveAsync(connectionString, businessId, professionalId, 1, 10)).IsSuccess);

        var result = await SaveAsync(connectionString, businessId, professionalId, 10, 12);

        Assert.False(result.IsSuccess);
        Assert.Same(CatalogErrors.DayOffOverlap, result.Exception);
        Assert.Equal("catalog.conflict.day_off_overlap", CatalogErrors.DayOffOverlap.Code);
    }

    [Fact]
    public async Task Touching_ranges_are_accepted()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();

        Assert.True((await SaveAsync(connectionString, businessId, professionalId, 1, 10)).IsSuccess);
        Assert.True((await SaveAsync(connectionString, businessId, professionalId, 11, 20)).IsSuccess);
        Assert.Equal(2L, await Scalar<long>(connectionString, "SELECT count(*) FROM catalog.days_off"));
    }

    [Fact]
    public async Task The_same_single_day_twice_is_rejected()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();
        Assert.True((await SaveAsync(connectionString, businessId, professionalId, 3, 3)).IsSuccess);

        Assert.False((await SaveAsync(connectionString, businessId, professionalId, 3, 3)).IsSuccess);
    }

    [Fact]
    public async Task Another_professional_can_take_the_same_days_off()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();
        Guid other;
        await using (var context = NewContext(connectionString))
        {
            var professional = Professional.Register(businessId, "Bia").TryGetValue(out var p) ? p : throw new InvalidOperationException();
            context.Professionals.Add(professional);
            await context.SaveChangesAsync();
            other = professional.Id;
        }

        Assert.True((await SaveAsync(connectionString, businessId, professionalId, 1, 10)).IsSuccess);
        Assert.True((await SaveAsync(connectionString, businessId, other, 1, 10)).IsSuccess);
    }

    [Fact]
    public async Task The_database_rejects_an_inverted_or_too_long_range()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();

        foreach (var (start, end) in new[] { (Day(5), Day(4)), (Day(1), Day(367)) })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(
                () => InsertRaw(connectionString, businessId, professionalId, start, end));
            Assert.Equal("ck_days_off_range", error.ConstraintName);
        }

        await InsertRaw(connectionString, businessId, professionalId, Day(1), Day(366));
    }

    [Fact]
    public async Task The_composite_foreign_key_rejects_another_business_and_cascades_on_delete()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => InsertRaw(connectionString, Guid.NewGuid(), professionalId, Day(1), Day(2)));
        Assert.Equal("fk_days_off_professionals", error.ConstraintName);

        await InsertRaw(connectionString, businessId, professionalId, Day(1), Day(2));
        await Run(connectionString, $"DELETE FROM catalog.professionals WHERE id = '{professionalId}'");
        Assert.Equal(0L, await Scalar<long>(connectionString, "SELECT count(*) FROM catalog.days_off"));
    }

    private static async Task<T> Scalar<T>(string connectionString, string sql) => (T)(await Run(connectionString, sql))!;

    private static async Task<object?> Run(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }
}
