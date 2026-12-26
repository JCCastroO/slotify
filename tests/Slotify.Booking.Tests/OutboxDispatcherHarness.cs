using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Slotify.Booking.Infrastructure;
using Slotify.Booking.Infrastructure.Persistence;
using Slotify.BuildingBlocks.Messaging;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;

namespace Slotify.Booking.Tests;

internal sealed class ConsumerProbe
{
    public ConcurrentQueue<(string Consumer, OutboxTestEvent Message, Guid Scope)> Calls { get; } = new();

    public Func<string, OutboxTestEvent, CancellationToken, Task> OnHandle { get; set; } = (_, _, _) => Task.CompletedTask;

    public IEnumerable<Guid> DeliveredIds => Calls.Select(call => call.Message.MessageId);

    public Task HandleAsync(string consumer, OutboxTestEvent message, Guid scope, CancellationToken cancellationToken)
    {
        Calls.Enqueue((consumer, message, scope));
        return OnHandle(consumer, message, cancellationToken);
    }
}

internal sealed class ScopeMarker
{
    public Guid Id { get; } = Guid.NewGuid();
}

internal sealed class FirstTestHandler(ConsumerProbe probe, ScopeMarker scope) : IIntegrationEventHandler<OutboxTestEvent>
{
    public const string Name = "booking.first_test";

    public Task HandleAsync(OutboxTestEvent message, CancellationToken cancellationToken) =>
        probe.HandleAsync(Name, message, scope.Id, cancellationToken);
}

internal sealed class SecondTestHandler(ConsumerProbe probe, ScopeMarker scope) : IIntegrationEventHandler<OutboxTestEvent>
{
    public const string Name = "booking.second_test";

    public Task HandleAsync(OutboxTestEvent message, CancellationToken cancellationToken) =>
        probe.HandleAsync(Name, message, scope.Id, cancellationToken);
}

internal sealed record OutboxRow(
    string Status,
    int Attempts,
    DateTimeOffset NextAttemptAt,
    DateTimeOffset? ProcessedAt,
    string? LastError);

internal static class OutboxDispatcherHarness
{
    public static readonly DateTimeOffset Now = new(2030, 5, 6, 10, 0, 0, TimeSpan.Zero);

    public static async Task<string> MigratedAsync(PostgresFixture postgres)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        return connectionString;
    }

    public static BookingDbContext NewContext(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<BookingDbContext>();
        builder.UseBookingNpgsql(connectionString);
        return new BookingDbContext(builder.Options);
    }

    public static IHost Build(
        string connectionString,
        FakeTimeProvider clock,
        ConsumerProbe probe,
        Action<IServiceCollection>? configure = null,
        bool twoConsumers = false,
        params (string Key, string Value)[] settings)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["ConnectionStrings:slotify"] = connectionString;
        builder.Configuration["Cleanup:Enabled"] = "false";
        builder.Configuration["Booking:ExpiryJob:Enabled"] = "false";
        builder.Configuration["Booking:Outbox:Enabled"] = "false";
        foreach (var (key, value) in settings)
        {
            builder.Configuration[key] = value;
        }

        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Trace);
        builder.Logging.AddFakeLogging();
        builder.AddBookingModule();
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddSingleton(probe);
        builder.Services.AddScoped<ScopeMarker>();
        builder.Services.AddIntegrationEvent<OutboxTestEvent>(OutboxTestEvent.TypeName);
        builder.Services.AddIntegrationEvent<OtherOutboxTestEvent>(OtherOutboxTestEvent.TypeName);
        builder.Services.AddIntegrationEventConsumer<OutboxTestEvent, FirstTestHandler>(FirstTestHandler.Name);
        if (twoConsumers)
        {
            builder.Services.AddIntegrationEventConsumer<OutboxTestEvent, SecondTestHandler>(SecondTestHandler.Name);
        }

        configure?.Invoke(builder.Services);
        return builder.Build();
    }

    public static OutboxDispatcher<BookingOutboxTransactions> Dispatcher(IHost host) =>
        host.Services.GetServices<IHostedService>().OfType<OutboxDispatcher<BookingOutboxTransactions>>().Single();

    public static IReadOnlyList<FakeLogRecord> Logs(IHost host) => host.Services.GetFakeLogCollector().GetSnapshot();

    public static IReadOnlyList<FakeLogRecord> DispatcherLogs(IHost host) =>
        [.. Logs(host).Where(record => record.Category?.Contains("OutboxDispatcher", StringComparison.Ordinal) == true)];

    public static MetricCollector<long> Collect(IHost host, string instrument) =>
        new(host.Services.GetRequiredService<IMeterFactory>(), "Slotify.Booking", instrument);

    public static long Total(MetricCollector<long> collector) => collector.GetMeasurementSnapshot().Sum(measurement => measurement.Value);

    // Seeded in id order with increasing occurred_at, all of them due before Now.
    public static async Task<Guid[]> SeedAsync(string connectionString, int count)
    {
        await using var context = NewContext(connectionString);
        var registry = new IntegrationEventRegistry();
        registry.Register<OutboxTestEvent>(OutboxTestEvent.TypeName);
        var writer = new OutboxWriter(registry);
        var ids = new Guid[count];
        for (var index = 0; index < count; index++)
        {
            var occurredAt = Now.AddMinutes(-10).AddSeconds(index);
            ids[index] = Guid.CreateVersion7(occurredAt);
            writer.Enqueue(context, new OutboxTestEvent(ids[index], occurredAt, Guid.NewGuid(), OutboxTestReason.TooLate));
        }

        await context.SaveChangesAsync();
        return ids;
    }

    public static async Task<Guid> InsertAsync(string connectionString, string type, string payload)
    {
        var id = Guid.CreateVersion7();
        await ExecuteAsync(
            connectionString,
            $"""
            INSERT INTO booking.outbox_messages (id, type, payload, occurred_at, attempts, next_attempt_at, status)
            VALUES ('{id}', '{type}', '{payload}', '2030-05-06T09:00:00Z', 0, '2030-05-06T09:00:00Z', 'pending')
            """);
        return id;
    }

    public static async Task<OutboxRow> RowAsync(string connectionString, Guid id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            $"SELECT status, attempts, next_attempt_at, processed_at, last_error FROM booking.outbox_messages WHERE id = '{id}'",
            connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return new OutboxRow(
            reader.GetString(0),
            reader.GetInt32(1),
            reader.GetFieldValue<DateTimeOffset>(2),
            reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3),
            reader.IsDBNull(4) ? null : reader.GetString(4));
    }

    public static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    public static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    public static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

internal sealed class CommitHook(Func<int, Task>? committing = null, Func<int, Task>? committed = null) : DbTransactionInterceptor
{
    private int commits;
    private int completed;

    public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        if (committing is not null)
        {
            await committing(Interlocked.Increment(ref commits));
        }

        return result;
    }

    public override async Task TransactionCommittedAsync(
        DbTransaction transaction,
        TransactionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        if (committed is not null)
        {
            await committed(Interlocked.Increment(ref completed));
        }
    }
}
