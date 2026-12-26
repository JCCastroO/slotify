using System.Diagnostics.Metrics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;

internal sealed record OutboxModule<TTransactions>(string Module, string Schema)
    where TTransactions : class, IOutboxTransactions;

internal sealed partial class OutboxDispatcher<TTransactions> : BackgroundService
    where TTransactions : class, IOutboxTransactions
{
    // Marks and releases must survive the shutdown, so they never use the stopping token.
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);

    private readonly IServiceScopeFactory scopeFactory;
    private readonly TimeProvider time;
    private readonly IOptionsMonitor<OutboxOptions> options;
    private readonly string module;
    private readonly OutboxStore store;
    private readonly OutboxMetrics metrics;
    private readonly ILookup<string, IntegrationEventConsumer> consumers;
    private readonly string[] consumedTypes;
    private readonly ILogger logger;

    public OutboxDispatcher(
        OutboxModule<TTransactions> outbox,
        IServiceScopeFactory scopeFactory,
        TimeProvider time,
        IOptionsMonitor<OutboxOptions> options,
        IntegrationEventRegistry registry,
        IEnumerable<IntegrationEventConsumer> registeredConsumers,
        IMeterFactory meterFactory,
        ILoggerFactory loggerFactory)
    {
        this.scopeFactory = scopeFactory;
        this.time = time;
        this.options = options;
        module = outbox.Module;
        store = new OutboxStore(outbox.Schema);
        metrics = new OutboxMetrics(meterFactory, module);
        consumers = registeredConsumers.ToLookup(consumer => registry.GetTypeName(consumer.EventType), StringComparer.Ordinal);
        consumedTypes = [.. consumers.Select(group => group.Key)];
        logger = loggerFactory.CreateLogger($"Slotify.{module}.OutboxDispatcher");
    }

    private OutboxOptions Settings => options.Get(module);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = Settings;
        if (!settings.Enabled)
        {
            LogDisabled();
            return;
        }

        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            if (!await RunOnceAsync(stoppingToken))
            {
                await Task.Delay(settings.PollInterval, time, stoppingToken)
                    .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    // True when a full batch was claimed and work was done, so the next claim should not wait.
    public async Task<bool> RunOnceAsync(CancellationToken stoppingToken)
    {
        try
        {
            return await DispatchBatchAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception exception)
        {
            var description = OutboxError.Describe(exception);
            if (stoppingToken.IsCancellationRequested)
            {
                LogFailedWhileStopping(description);
            }
            else
            {
                LogFailed(description);
            }

            return false;
        }
    }

    private async Task<bool> DispatchBatchAsync(CancellationToken stoppingToken)
    {
        var settings = Settings;
        var now = UtcNow();
        var leaseEnd = Truncate(now + settings.LeaseDuration);
        var claim = await InTransactionAsync(
            (transactions, token) => store.ClaimAsync(transactions.Context, consumedTypes, settings.BatchSize, now, leaseEnd, token),
            stoppingToken);
        metrics.PendingCounted(claim.Pending);

        var finished = 0;
        foreach (var message in claim.Messages)
        {
            if (stoppingToken.IsCancellationRequested
                || leaseEnd - time.GetUtcNow() < settings.DeliveryTimeout + OutboxOptions.LeaseMargin)
            {
                break;
            }

            var delivery = await DeliverAsync(message, settings.DeliveryTimeout, stoppingToken);
            if (delivery.Interrupted)
            {
                break;
            }

            await MarkAsync(message, leaseEnd, delivery.Failure);
            finished++;
        }

        if (finished < claim.Messages.Count)
        {
            await ReleaseAsync([.. claim.Messages.Skip(finished).Select(message => message.Id)], leaseEnd);
        }

        return finished > 0 && claim.Messages.Count == settings.BatchSize;
    }

    private async Task<Delivery> DeliverAsync(OutboxMessage message, TimeSpan deliveryTimeout, CancellationToken stoppingToken)
    {
        using var timeout = new CancellationTokenSource(deliveryTimeout, time);
        using var delivery = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, stoppingToken);
        Exception? firstFailure = null;
        foreach (var consumer in consumers[message.Type])
        {
            if (stoppingToken.IsCancellationRequested)
            {
                return new Delivery(true, null);
            }

            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var integrationEvent = Read(message.Payload, consumer.EventType);
                await consumer.HandleAsync(scope.ServiceProvider, integrationEvent, delivery.Token);
            }
            catch (Exception) when (stoppingToken.IsCancellationRequested)
            {
                return new Delivery(true, null);
            }
            catch (Exception exception)
            {
                LogAttemptFailed(message.Id, consumer.Name, message.Attempts + 1, exception.GetType().FullName);
                firstFailure ??= exception;
            }
        }

        return new Delivery(false, firstFailure);
    }

    private static IIntegrationEvent Read(string payload, Type eventType) =>
        JsonSerializer.Deserialize(payload, eventType, IntegrationEventJson.Options) as IIntegrationEvent
        ?? throw new JsonException("The payload is empty.");

    private async Task MarkAsync(OutboxMessage message, DateTimeOffset token, Exception? failure)
    {
        using var write = new CancellationTokenSource(WriteTimeout, time);
        var now = UtcNow();
        if (failure is null)
        {
            var marked = await InTransactionAsync(
                (transactions, ct) => store.MarkProcessedAsync(transactions.Context, message.Id, token, now, ct),
                write.Token);
            if (marked > 0)
            {
                metrics.Dispatched(message.Type);
            }

            return;
        }

        var attempts = message.Attempts + 1;
        var lastError = OutboxError.Describe(failure);
        if (OutboxBackoff.DelayAfter(attempts) is { } delay)
        {
            var nextAttemptAt = Truncate(now + delay);
            await InTransactionAsync(
                (transactions, ct) => store.MarkForRetryAsync(
                    transactions.Context, message.Id, token, attempts, nextAttemptAt, lastError, ct),
                write.Token);
            return;
        }

        var dead = await InTransactionAsync(
            (transactions, ct) => store.MarkDeadAsync(transactions.Context, message.Id, token, attempts, lastError, ct),
            write.Token);
        if (dead > 0)
        {
            metrics.Dead(message.Type);
            LogDead(message.Id);
        }
    }

    private async Task ReleaseAsync(Guid[] ids, DateTimeOffset token)
    {
        using var write = new CancellationTokenSource(WriteTimeout, time);
        var now = UtcNow();
        await InTransactionAsync(
            (transactions, ct) => store.ReleaseAsync(transactions.Context, ids, token, now, ct),
            write.Token);
    }

    private async Task<T> InTransactionAsync<T>(
        Func<TTransactions, CancellationToken, Task<T>> work,
        CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var transactions = scope.ServiceProvider.GetRequiredService<TTransactions>();
        return await transactions.ExecuteAsync(ct => work(transactions, ct), cancellationToken);
    }

    private DateTimeOffset UtcNow() => Truncate(time.GetUtcNow());

    // timestamptz keeps microseconds, and the claim token is compared for equality.
    private static DateTimeOffset Truncate(DateTimeOffset value) =>
        new(value.UtcTicks - (value.UtcTicks % TimeSpan.TicksPerMicrosecond), TimeSpan.Zero);

    private readonly record struct Delivery(bool Interrupted, Exception? Failure);

    [LoggerMessage(Level = LogLevel.Information, Message = "Outbox dispatcher is disabled")]
    private partial void LogDisabled();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {MessageId} failed in {Consumer}, attempt {Attempt}: {ExceptionType}")]
    private partial void LogAttemptFailed(Guid messageId, string consumer, int attempt, string? exceptionType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbox message {MessageId} is dead")]
    private partial void LogDead(Guid messageId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbox dispatch failed: {ExceptionType}")]
    private partial void LogFailed(string exceptionType);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Outbox dispatch failed while stopping: {ExceptionType}")]
    private partial void LogFailedWhileStopping(string exceptionType);
}
