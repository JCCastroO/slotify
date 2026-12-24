using Microsoft.EntityFrameworkCore;
using Npgsql;
using OperationResult;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;
using Slotify.Catalog.Infrastructure.Persistence;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class WorkingIntervalPersistenceTests(PostgresFixture postgres)
{
    private static readonly TimeSpan LockWait = TimeSpan.FromMilliseconds(750);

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

    private static DayInput Day(int day, params (string Start, string End)[] intervals) =>
        new(day, [.. intervals.Select(i => new IntervalInput(i.Start, i.End))]);

    private static async Task SaveWeekAsync(string connectionString, Guid businessId, Guid professionalId, params DayInput[] days)
    {
        var schedule = new WeeklySchedule(businessId, professionalId);
        Assert.True(schedule.Replace(days).IsSuccess);
        await using var context = NewContext(connectionString);
        context.WorkingIntervals.AddRange(schedule.Intervals);
        await context.SaveChangesAsync();
    }

    private static async Task<List<(int Day, string Start, string End)>> ReadWeekAsync(string connectionString, Guid professionalId)
    {
        await using var context = NewContext(connectionString);
        var rows = await context.WorkingIntervals.AsNoTracking().Where(i => i.ProfessionalId == professionalId).ToListAsync();
        return [.. rows
            .OrderBy(i => IsoDay.ToIso(i.Day)).ThenBy(i => i.Start)
            .Select(i => (IsoDay.ToIso(i.Day), i.Start.ToString("HH:mm"), i.End.ToString("HH:mm")))];
    }

    [Fact]
    public async Task A_week_with_a_lunch_break_and_a_sunday_is_read_back_identical()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();
        await SaveWeekAsync(
            connectionString,
            businessId,
            professionalId,
            Day(1, ("09:00", "12:00"), ("13:00", "18:00")),
            Day(5, ("08:30", "23:55")),
            Day(7, ("00:00", "00:05")));

        var week = await ReadWeekAsync(connectionString, professionalId);

        Assert.Equal(
            [(1, "09:00", "12:00"), (1, "13:00", "18:00"), (5, "08:30", "23:55"), (7, "00:00", "00:05")],
            week);
        Assert.Equal((short)7, await Scalar<short>(connectionString, "SELECT day_of_week FROM catalog.working_intervals ORDER BY day_of_week DESC LIMIT 1"));
    }

    [Fact]
    public async Task An_empty_week_is_read_back_empty()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();

        await SaveWeekAsync(connectionString, businessId, professionalId);

        Assert.Empty(await ReadWeekAsync(connectionString, professionalId));
    }

    [Fact]
    public async Task Start_and_end_are_time_columns_never_timestamptz()
    {
        var (connectionString, _, _) = await SeedAsync();

        Assert.Equal(
            2L,
            await Scalar<long>(
                connectionString,
                "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'catalog' AND table_name = 'working_intervals' " +
                "AND column_name IN ('start_time', 'end_time') AND data_type = 'time without time zone'"));
        Assert.Equal(
            0L,
            await Scalar<long>(
                connectionString,
                "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'catalog' AND table_name = 'working_intervals' " +
                "AND data_type LIKE 'timestamp%'"));
    }

    [Theory]
    [InlineData("09:00", "09:00", "ck_working_intervals_range")]
    [InlineData("10:00", "09:00", "ck_working_intervals_range")]
    [InlineData("09:01", "10:00", "ck_working_intervals_grid")]
    [InlineData("09:00", "10:03", "ck_working_intervals_grid")]
    [InlineData("09:00:30", "10:00", "ck_working_intervals_grid")]
    public async Task The_database_rejects_a_raw_interval_that_breaks_the_rules(string start, string end, string constraint)
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();

        var error = await Assert.ThrowsAsync<PostgresException>(() => InsertRaw(connectionString, businessId, professionalId, 1, start, end));

        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Equal(constraint, error.ConstraintName);
    }

    [Fact]
    public async Task The_database_rejects_a_day_of_week_outside_1_to_7()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();

        foreach (var day in new[] { 0, 8 })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(
                () => InsertRaw(connectionString, businessId, professionalId, day, "09:00", "10:00"));
            Assert.Equal("ck_working_intervals_day_of_week", error.ConstraintName);
        }
    }

    [Fact]
    public async Task The_database_rejects_a_second_interval_with_the_same_day_and_start()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();
        await InsertRaw(connectionString, businessId, professionalId, 2, "09:00", "10:00");

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => InsertRaw(connectionString, businessId, professionalId, 2, "09:00", "11:00"));

        Assert.Equal(PostgresErrorCodes.UniqueViolation, error.SqlState);
        Assert.Equal("ux_working_intervals_professional_day_start", error.ConstraintName);
    }

    [Fact]
    public async Task The_composite_foreign_key_rejects_a_professional_of_another_business_and_cascades_on_delete()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();

        var error = await Assert.ThrowsAsync<PostgresException>(
            () => InsertRaw(connectionString, Guid.NewGuid(), professionalId, 1, "09:00", "10:00"));
        Assert.Equal("fk_working_intervals_professionals", error.ConstraintName);

        await InsertRaw(connectionString, businessId, professionalId, 1, "09:00", "10:00");
        await Run(connectionString, $"DELETE FROM catalog.professionals WHERE id = '{professionalId}'");
        Assert.Equal(0L, await Scalar<long>(connectionString, "SELECT count(*) FROM catalog.working_intervals"));
    }

    [Fact]
    public async Task GetForUpdate_returns_the_professional_and_null_for_another_business()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();
        await using var context = NewContext(connectionString);
        var repository = new ProfessionalRepository(context);

        Assert.Equal(professionalId, (await repository.GetForUpdateAsync(businessId, professionalId, default))?.Id);
        Assert.Null(await repository.GetForUpdateAsync(Guid.NewGuid(), professionalId, default));
    }

    [Fact]
    public async Task A_second_locker_waits_until_the_first_commits()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();
        var release = new TaskCompletionSource();
        var firstLocked = new TaskCompletionSource();
        var first = HoldLockAsync(connectionString, businessId, professionalId, firstLocked, release.Task);
        await firstLocked.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var secondLocked = new TaskCompletionSource();
        var second = HoldLockAsync(connectionString, businessId, professionalId, secondLocked, Task.CompletedTask);

        Assert.False(
            await Task.WhenAny(secondLocked.Task, Task.Delay(LockWait)) == secondLocked.Task,
            "The second locker must wait while the first holds the lock.");

        release.SetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(15));

        await secondLocked.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await second.WaitAsync(TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task The_lock_does_not_block_an_assign_or_a_working_interval_insert_on_the_same_professional()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();
        var service = Service.Create(businessId, "Cut", 30, 5000).TryGetValue(out var s) ? s : throw new InvalidOperationException();
        await using (var seed = NewContext(connectionString))
        {
            seed.Services.Add(service);
            await seed.SaveChangesAsync();
        }

        var release = new TaskCompletionSource();
        var locked = new TaskCompletionSource();
        var holder = HoldLockAsync(connectionString, businessId, professionalId, locked, release.Task);
        await locked.Task.WaitAsync(TimeSpan.FromSeconds(15));

        try
        {
            await Run(
                connectionString,
                "INSERT INTO catalog.professional_services (business_id, professional_id, service_id) " +
                $"VALUES ('{businessId}', '{professionalId}', '{service.Id}')").WaitAsync(TimeSpan.FromSeconds(10));
            await InsertRaw(connectionString, businessId, professionalId, 1, "09:00", "10:00").WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            release.SetResult();
            await holder.WaitAsync(TimeSpan.FromSeconds(15));
        }
    }

    [Fact]
    public async Task The_lock_query_touches_only_the_professionals_table()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();
        var commands = new List<string>();
        var builder = new DbContextOptionsBuilder<CatalogDbContext>();
        builder.UseCatalogNpgsql(connectionString);
        builder.LogTo(commands.Add, Microsoft.Extensions.Logging.LogLevel.Information);
        await using var context = new CatalogDbContext(builder.Options);

        await ((ICatalogTransactions)context).ExecuteAsync<bool>(
            async cancellationToken =>
            {
                await new ProfessionalRepository(context).GetForUpdateAsync(businessId, professionalId, cancellationToken);
                return Result.Success(true);
            },
            null,
            default);

        var sql = string.Join('\n', commands);
        Assert.Contains("FOR NO KEY UPDATE", sql);
        Assert.DoesNotContain("professional_services", sql);
        Assert.DoesNotContain("JOIN", sql, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task HoldLockAsync(
        string connectionString,
        Guid businessId,
        Guid professionalId,
        TaskCompletionSource locked,
        Task release)
    {
        await using var context = NewContext(connectionString);
        await ((ICatalogTransactions)context).ExecuteAsync<bool>(
            async cancellationToken =>
            {
                await new ProfessionalRepository(context).GetForUpdateAsync(businessId, professionalId, cancellationToken);
                locked.TrySetResult();
                await release;
                return Result.Success(true);
            },
            null,
            default);
    }

    private static Task InsertRaw(string connectionString, Guid businessId, Guid professionalId, int day, string start, string end) =>
        Run(
            connectionString,
            "INSERT INTO catalog.working_intervals (id, business_id, professional_id, day_of_week, start_time, end_time) " +
            $"VALUES ('{Guid.NewGuid()}', '{businessId}', '{professionalId}', {day}, '{start}', '{end}')");

    private static async Task<T> Scalar<T>(string connectionString, string sql) => (T)(await Run(connectionString, sql))!;

    private static async Task<object?> Run(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }
}
