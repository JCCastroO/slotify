using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using OperationResult;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;
using Slotify.Catalog.Infrastructure.Persistence;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class SetWorkingHoursConcurrencyTests(PostgresFixture postgres)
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

    private static async Task<Result<WeeklySchedule>> SetAsync(
        string connectionString,
        Guid businessId,
        Guid professionalId,
        IReadOnlyList<DayInput> days,
        Func<Task>? afterLock = null)
    {
        await using var context = NewContext(connectionString);
        IProfessionalRepository professionals = new ProfessionalRepository(context);
        if (afterLock is not null)
        {
            professionals = new HookedProfessionalRepository(professionals, afterLock);
        }

        var handler = new SetWorkingHoursHandler(
            new BusinessRepository(context),
            professionals,
            new WeeklyScheduleRepository(context),
            context,
            context,
            NewMetrics(),
            NullLogger<SetWorkingHoursHandler>.Instance);
        return await handler.Handle(new SetWorkingHours(OwnerId, businessId, professionalId, days), default);
    }

    private async Task<(string ConnectionString, Guid BusinessId, Guid ProfessionalId)> SeedAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        var business = Business.Register(OwnerId, "Acme", "America/Sao_Paulo").TryGetValue(out var b) ? b : throw new InvalidOperationException();
        var professional = Professional.Register(business.Id, "Ana").TryGetValue(out var p) ? p : throw new InvalidOperationException();
        context.Businesses.Add(business);
        context.Professionals.Add(professional);
        await context.SaveChangesAsync();
        return (connectionString, business.Id, professional.Id);
    }

    private static async Task<List<(int Day, string Start, string End)>> ReadWeekAsync(string connectionString, Guid professionalId)
    {
        await using var context = NewContext(connectionString);
        var rows = await context.WorkingIntervals.AsNoTracking().Where(i => i.ProfessionalId == professionalId).ToListAsync();
        return [.. rows
            .OrderBy(i => IsoDay.ToIso(i.Day)).ThenBy(i => i.Start)
            .Select(i => (IsoDay.ToIso(i.Day), i.Start.ToString("HH:mm"), i.End.ToString("HH:mm")))];
    }

    private static DayInput Day(int day, params (string Start, string End)[] intervals) =>
        new(day, [.. intervals.Select(i => new IntervalInput(i.Start, i.End))]);

    private static readonly DayInput[] WeekA = [Day(1, ("08:00", "12:00"), ("13:00", "17:00")), Day(2, ("08:00", "12:00")), Day(3, ("08:00", "12:00"))];

    private static readonly DayInput[] WeekB = [Day(4, ("14:00", "20:00")), Day(5, ("14:00", "20:00")), Day(6, ("10:00", "11:00"), ("12:00", "13:00"))];

    private static List<(int, string, string)> Expected(params DayInput[] days) =>
        [.. days.OrderBy(d => d.Day).SelectMany(d => d.Intervals!.OrderBy(i => i.Start).Select(i => (d.Day, i.Start!, i.End!)))];

    [Fact]
    public async Task A_valid_put_replaces_the_whole_previous_week()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();
        Assert.True((await SetAsync(connectionString, businessId, professionalId, WeekA)).IsSuccess);

        var result = await SetAsync(connectionString, businessId, professionalId, WeekB);

        Assert.True(result.IsSuccess);
        Assert.Equal(Expected(WeekB), await ReadWeekAsync(connectionString, professionalId));
    }

    [Fact]
    public async Task Putting_the_same_week_twice_is_idempotent()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();

        Assert.True((await SetAsync(connectionString, businessId, professionalId, WeekA)).IsSuccess);
        Assert.True((await SetAsync(connectionString, businessId, professionalId, WeekA)).IsSuccess);

        Assert.Equal(Expected(WeekA), await ReadWeekAsync(connectionString, professionalId));
    }

    [Fact]
    public async Task An_empty_put_clears_the_week()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();
        await SetAsync(connectionString, businessId, professionalId, WeekA);

        var result = await SetAsync(connectionString, businessId, professionalId, []);

        Assert.True(result.IsSuccess);
        Assert.Empty(await ReadWeekAsync(connectionString, professionalId));
    }

    [Theory]
    [InlineData("09:00", "09:03")]
    [InlineData("12:00", "09:00")]
    [InlineData("09:00", "24:00")]
    public async Task An_invalid_put_leaves_the_previous_week_unchanged(string start, string end)
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();
        await SetAsync(connectionString, businessId, professionalId, WeekA);

        var result = await SetAsync(connectionString, businessId, professionalId, [Day(1, ("09:00", "10:00")), Day(2, (start, end))]);

        Assert.False(result.IsSuccess);
        Assert.Equal(Expected(WeekA), await ReadWeekAsync(connectionString, professionalId));
    }

    [Fact]
    public async Task An_overlapping_put_leaves_the_previous_week_unchanged()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();
        await SetAsync(connectionString, businessId, professionalId, WeekA);

        var result = await SetAsync(connectionString, businessId, professionalId, [Day(1, ("09:00", "12:00"), ("11:00", "13:00"))]);

        Assert.False(result.IsSuccess);
        Assert.Equal(Expected(WeekA), await ReadWeekAsync(connectionString, professionalId));
    }

    [Fact]
    public async Task A_put_for_a_foreign_business_or_unknown_professional_writes_nothing()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();
        await SetAsync(connectionString, businessId, professionalId, WeekA);

        var foreignBusiness = await SetAsync(connectionString, Guid.NewGuid(), professionalId, WeekB);
        var unknownProfessional = await SetAsync(connectionString, businessId, Guid.NewGuid(), WeekB);

        Assert.Same(CatalogErrors.BusinessNotFound, foreignBusiness.Exception);
        Assert.Same(CatalogErrors.ProfessionalNotFound, unknownProfessional.Exception);
        Assert.Equal(Expected(WeekA), await ReadWeekAsync(connectionString, professionalId));
    }

    [Fact]
    public async Task A_second_put_waits_for_the_professional_lock_and_the_result_is_exactly_the_last_week()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();
        Task<Result<WeeklySchedule>>? second = null;

        var first = await SetAsync(
            connectionString,
            businessId,
            professionalId,
            WeekA,
            async () =>
            {
                second = Task.Run(() => SetAsync(connectionString, businessId, professionalId, WeekB));
                await Task.Delay(TimeSpan.FromMilliseconds(750));
                Assert.False(second.IsCompleted);
            });

        Assert.True(first.IsSuccess);
        Assert.True((await second!).IsSuccess);
        Assert.Equal(Expected(WeekB), await ReadWeekAsync(connectionString, professionalId));
    }

    [Fact]
    public async Task Concurrent_puts_never_produce_a_mixed_week()
    {
        var (connectionString, businessId, professionalId) = await SeedAsync();
        DayInput[][] weeks = [WeekA, WeekB];

        for (var round = 0; round < 10; round++)
        {
            var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(i =>
                Task.Run(() => SetAsync(connectionString, businessId, professionalId, weeks[i % 2]))));

            Assert.All(results, result => Assert.True(result.IsSuccess));
            var week = await ReadWeekAsync(connectionString, professionalId);
            Assert.True(
                week.SequenceEqual(Expected(WeekA)) || week.SequenceEqual(Expected(WeekB)),
                $"Mixed week in round {round}: {string.Join(", ", week)}");
        }
    }

    private sealed class HookedProfessionalRepository(IProfessionalRepository inner, Func<Task> afterLock) : IProfessionalRepository
    {
        public void Add(Professional professional) => inner.Add(professional);

        public Task<Professional?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            inner.GetByIdAsync(id, cancellationToken);

        public async Task<Professional?> GetForUpdateAsync(Guid businessId, Guid professionalId, CancellationToken cancellationToken)
        {
            var professional = await inner.GetForUpdateAsync(businessId, professionalId, cancellationToken);
            await afterLock();
            return professional;
        }

        public Task<IReadOnlyList<Professional>> ListByBusinessAsync(Guid businessId, bool? isActive, CancellationToken cancellationToken) =>
            inner.ListByBusinessAsync(businessId, isActive, cancellationToken);

        public Task<int> CountActiveByBusinessAsync(Guid businessId, CancellationToken cancellationToken) =>
            inner.CountActiveByBusinessAsync(businessId, cancellationToken);
    }
}
