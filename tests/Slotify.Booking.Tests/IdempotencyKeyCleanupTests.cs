using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Time.Testing;
using Slotify.Booking.Application;
using Slotify.Booking.Infrastructure.Persistence;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class IdempotencyKeyCleanupTests(PostgresFixture postgres)
{
    private static readonly byte[] Hash = IdempotencyRequestHash.Compute(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UnixEpoch);

    private static readonly DateTimeOffset Start = new(2030, 5, 6, 12, 0, 0, TimeSpan.Zero);

    private static BookingDbContext NewContext(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<BookingDbContext>();
        builder.UseBookingNpgsql(connectionString);
        return new BookingDbContext(builder.Options);
    }

    private async Task<string> MigratedAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        return connectionString;
    }

    private static async Task InsertAsync(string connectionString, string key, DateTimeOffset createdAt)
    {
        await using var context = NewContext(connectionString);
        await context.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO booking.idempotency_keys (client_id, key, request_hash, created_at)
            VALUES ({Guid.NewGuid()}, {key}, {Hash}, {createdAt})
            """);
    }

    private static async Task<string[]> RemainingAsync(string connectionString)
    {
        await using var context = NewContext(connectionString);
        return [.. (await context.Database.SqlQuery<string>($"SELECT key AS \"Value\" FROM booking.idempotency_keys").ToListAsync()).Order()];
    }

    private static (IdempotencyKeyCleanup Cleanup, MetricCollector<long> Deleted, BookingDbContext Context, ServiceProvider Provider) Create(
        string connectionString, int batchSize = 1000)
    {
        var meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
        var provider = new ServiceCollection().BuildServiceProvider();
        var context = NewContext(connectionString);
        var metrics = new BookingMetrics(meterFactory);
        var deleted = new MetricCollector<long>(meterFactory, BookingMetrics.MeterName, BookingMetrics.IdempotencyKeysDeletedName);
        var cleanup = new IdempotencyKeyCleanup(
            new IdempotencyKeys(context), new IdempotencyKeyCleanupOptions { BatchSize = batchSize }, metrics);
        return (cleanup, deleted, context, provider);
    }

    [Fact]
    public async Task Keys_younger_than_24_hours_stay_and_older_ones_are_deleted()
    {
        var connectionString = await MigratedAsync();
        var clock = new FakeTimeProvider(Start);
        await InsertAsync(connectionString, "young", clock.GetUtcNow() - TimeSpan.FromHours(23) - TimeSpan.FromMinutes(59));
        await InsertAsync(connectionString, "old", clock.GetUtcNow() - TimeSpan.FromHours(24) - TimeSpan.FromMinutes(1));
        var (cleanup, _, context, provider) = Create(connectionString);
        await using var _ctx = context;
        await using var _prov = provider;

        var deleted = await cleanup.RunAsync(clock.GetUtcNow(), default);

        Assert.Equal(1, deleted);
        Assert.Equal(["young"], await RemainingAsync(connectionString));
    }

    [Fact]
    public async Task Keys_are_deleted_in_batches_until_none_are_left_and_the_metric_adds_the_rows()
    {
        var connectionString = await MigratedAsync();
        var now = Start;
        for (var i = 0; i < 7; i++)
        {
            await InsertAsync(connectionString, $"old-{i}", now - TimeSpan.FromDays(2));
        }

        await InsertAsync(connectionString, "young", now - TimeSpan.FromHours(1));
        var (cleanup, deleted, context, provider) = Create(connectionString, batchSize: 3);
        await using var _ctx = context;
        await using var _prov = provider;

        var total = await cleanup.RunAsync(now, default);

        Assert.Equal(7, total);
        Assert.Equal(["young"], await RemainingAsync(connectionString));
        Assert.Equal(7, deleted.GetMeasurementSnapshot().EvaluateAsCounter());
    }
}
