using System.Data.Common;
using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Slotify.Booking.Application;
using Slotify.Booking.Domain;
using Slotify.Booking.Infrastructure;
using Slotify.Booking.Infrastructure.Persistence;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class ExpiryJobPersistenceTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Created = new(2030, 5, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Due = Created + Reservation.PaymentWindow;

    private static BookingDbContext NewContext(string connectionString, params IInterceptor[] interceptors)
    {
        var builder = new DbContextOptionsBuilder<BookingDbContext>();
        builder.UseBookingNpgsql(connectionString);
        builder.AddInterceptors(interceptors);
        return new BookingDbContext(builder.Options);
    }

    private async Task<string> MigratedAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        return connectionString;
    }

    private static async Task<Guid[]> SeedAsync(string connectionString, int count, DateTimeOffset createdAt)
    {
        await using var context = NewContext(connectionString);
        var reservations = Enumerable.Range(0, count)
            .Select(_ => Reservation.Create(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Created.AddDays(5),
                new BookedService("Cut", 45, 5000, "BRL"), createdAt))
            .ToArray();
        context.Reservations.AddRange(reservations);
        await context.SaveChangesAsync();
        return reservations.Select(reservation => reservation.Id).ToArray();
    }

    private static IHost Build(string connectionString, TimeProvider clock, bool jobEnabled = false)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["ConnectionStrings:slotify"] = connectionString;
        builder.Configuration["Cleanup:Enabled"] = "false";
        builder.Configuration["Booking:ExpiryJob:Enabled"] = jobEnabled.ToString();
        builder.Configuration["Booking:Outbox:Enabled"] = "false";
        builder.AddBookingModule();
        builder.Services.AddSingleton(clock);
        return builder.Build();
    }

    private static ExpireOverdueBookingsService Job(IHost host) =>
        host.Services.GetServices<IHostedService>().OfType<ExpireOverdueBookingsService>().Single();

    private static MetricCollector<long> CollectExpired(IHost host) =>
        new(host.Services.GetRequiredService<IMeterFactory>(), BookingMetrics.MeterName, BookingMetrics.BookingsExpiredName);

    [Fact]
    public async Task Expires_at_exactly_expires_at_and_only_overdue_pending_bookings()
    {
        var connectionString = await MigratedAsync();
        var seeded = await SeedAsync(connectionString, 3, Created);
        var (overdue, confirmed, cancelled) = (seeded[0], seeded[1], seeded[2]);
        var notYetDue = (await SeedAsync(connectionString, 1, Created.AddSeconds(1)))[0];
        await ExecuteAsync(connectionString, $"UPDATE booking.bookings SET status = 'confirmed' WHERE id = '{confirmed}'");
        await ExecuteAsync(connectionString, $"UPDATE booking.bookings SET status = 'cancelled', cancelled_at = now(), cancelled_by = client_id WHERE id = '{cancelled}'");
        var clock = new FakeTimeProvider(Due.AddMilliseconds(-1));
        using var host = Build(connectionString, clock);
        var collector = CollectExpired(host);

        await Job(host).RunOnceAsync(default);

        Assert.Equal(("pending", 1), await StateAsync(connectionString, overdue));
        Assert.Empty(collector.GetMeasurementSnapshot());

        clock.Advance(TimeSpan.FromMilliseconds(1));
        await Job(host).RunOnceAsync(default);
        await Job(host).RunOnceAsync(default);

        Assert.Equal(("expired", 2), await StateAsync(connectionString, overdue));
        Assert.Equal(("confirmed", 1), await StateAsync(connectionString, confirmed));
        Assert.Equal(("cancelled", 1), await StateAsync(connectionString, cancelled));
        Assert.Equal(("pending", 1), await StateAsync(connectionString, notYetDue));
        var measurement = Assert.Single(collector.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        Assert.Equal(BookingMetrics.JobExpirySource, Assert.Single(measurement.Tags).Value);
        Assert.True(measurement.Tags.ContainsKey(BookingMetrics.SourceTag));
    }

    [Fact]
    public async Task The_running_job_expires_a_booking_on_the_tick_after_it_is_due()
    {
        var connectionString = await MigratedAsync();
        var id = (await SeedAsync(connectionString, 1, Created))[0];
        var alreadyOverdue = (await SeedAsync(connectionString, 1, Created.AddSeconds(-30)))[0];
        var clock = new FakeTimeProvider(Due.AddSeconds(-30));
        using var host = Build(connectionString, clock, jobEnabled: true);
        var collector = CollectExpired(host);
        await host.StartAsync();

        await collector.WaitForMeasurementsAsync(1).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(("expired", 2), await StateAsync(connectionString, alreadyOverdue));
        Assert.Equal(("pending", 1), await StateAsync(connectionString, id));

        clock.Advance(TimeSpan.FromSeconds(30));
        await collector.WaitForMeasurementsAsync(2).WaitAsync(TimeSpan.FromSeconds(30));
        await host.StopAsync();

        Assert.Equal(("expired", 2), await StateAsync(connectionString, id));
    }

    [Fact]
    public async Task Several_instances_running_together_expire_each_booking_once()
    {
        const int instances = 4;
        const int bookings = 25;
        var connectionString = await MigratedAsync();
        var ids = await SeedAsync(connectionString, bookings, Created);
        var clock = new FakeTimeProvider(Due);
        var hosts = Enumerable.Range(0, instances).Select(_ => Build(connectionString, clock)).ToArray();
        var collectors = hosts.Select(CollectExpired).ToArray();

        Task runs;
        await using (var blocker = await LockRowAsync(connectionString, ids[0]))
        {
            runs = Task.WhenAll(hosts.Select(host => Job(host).RunOnceAsync(default)));
            await WaitForLockWaitersAsync(connectionString, instances);
            await blocker.CommitAsync();
        }

        await runs.WaitAsync(TimeSpan.FromSeconds(30));

        foreach (var id in ids)
        {
            Assert.Equal(("expired", 2), await StateAsync(connectionString, id));
        }

        Assert.Equal(bookings, collectors.Sum(collector => collector.GetMeasurementSnapshot().Sum(measurement => measurement.Value)));
        foreach (var host in hosts)
        {
            host.Dispose();
        }
    }

    [Fact]
    public async Task A_booking_confirmed_while_the_job_waits_on_its_row_lock_stays_confirmed()
    {
        var connectionString = await MigratedAsync();
        var id = (await SeedAsync(connectionString, 1, Created))[0];
        using var host = Build(connectionString, new FakeTimeProvider(Due));
        var collector = CollectExpired(host);

        Task run;
        await using (var confirming = await LockRowAsync(connectionString, id))
        {
            run = Job(host).RunOnceAsync(default);
            await WaitForLockWaitersAsync(connectionString, 1);
            await confirming.ExecuteAsync($"UPDATE booking.bookings SET status = 'confirmed', version = version + 1 WHERE id = '{id}'");
            await confirming.CommitAsync();
        }

        await run.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(("confirmed", 2), await StateAsync(connectionString, id));
        Assert.Empty(collector.GetMeasurementSnapshot());
    }

    [Fact]
    public async Task A_transient_database_error_is_retried_and_the_rows_are_counted_once()
    {
        var connectionString = await MigratedAsync();
        var id = (await SeedAsync(connectionString, 1, Created))[0];
        var fault = new FailFirstNonQuery();
        await using var context = NewContext(connectionString, fault);
        using var services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        var meterFactory = services.GetRequiredService<IMeterFactory>();
        using var collector = new MetricCollector<long>(meterFactory, BookingMetrics.MeterName, BookingMetrics.BookingsExpiredName);
        var expiry = new OverdueBookingExpiry(new ReservationRepository(context), new BookingMetrics(meterFactory));

        var expired = await expiry.RunAsync(Due, default);

        Assert.Equal(1, expired);
        Assert.Equal(2, fault.Attempts);
        Assert.Equal(("expired", 2), await StateAsync(connectionString, id));
        Assert.Equal(1, Assert.Single(collector.GetMeasurementSnapshot()).Value);
    }

    private sealed class FailFirstNonQuery : DbCommandInterceptor
    {
        public int Attempts { get; private set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default) =>
            ++Attempts == 1
                ? throw new PostgresException("deadlock detected", "ERROR", "ERROR", PostgresErrorCodes.DeadlockDetected)
                : ValueTask.FromResult(result);
    }

    private sealed class RowLock(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        public async Task ExecuteAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            await command.ExecuteNonQueryAsync();
        }

        public Task CommitAsync() => transaction.CommitAsync();

        public async ValueTask DisposeAsync()
        {
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    private static async Task<RowLock> LockRowAsync(string connectionString, Guid id)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var rowLock = new RowLock(connection, await connection.BeginTransactionAsync());
        await rowLock.ExecuteAsync($"SELECT 1 FROM booking.bookings WHERE id = '{id}' FOR NO KEY UPDATE");
        return rowLock;
    }

    private static async Task WaitForLockWaitersAsync(string connectionString, int expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        long waiting;
        do
        {
            await Task.Delay(20);
            waiting = await ScalarAsync<long>(
                connectionString,
                "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'");
        }
        while (waiting < expected && DateTime.UtcNow < deadline);

        Assert.Equal(expected, waiting);
    }

    private static async Task<(string Status, int Version)> StateAsync(string connectionString, Guid id) =>
        (await ScalarAsync<string>(connectionString, $"SELECT status FROM booking.bookings WHERE id = '{id}'"),
            await ScalarAsync<int>(connectionString, $"SELECT version FROM booking.bookings WHERE id = '{id}'"));

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<T> ScalarAsync<T>(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }
}
