using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using OperationResult;
using Slotify.BuildingBlocks.Messaging;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;
using Slotify.Payments.Application;
using Slotify.Payments.Infrastructure;
using Slotify.Payments.Infrastructure.Persistence;

namespace Slotify.Payments.Tests;

[Collection(PostgresCollection.Name)]
public class PaymentsOutboxDispatcherTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Now = new(2030, 5, 6, 10, 0, 0, TimeSpan.Zero);

    private readonly List<Guid> delivered = [];

    private readonly List<bool> verifications = [];

    [Fact]
    public async Task The_payments_dispatcher_delivers_from_its_own_table_through_its_transactions_port()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        using var host = Build(connectionString, ("Payments:Outbox:Enabled", "false"));
        await host.Services.MigratePaymentsModuleAsync();
        var message = new PaymentsTestEvent(Guid.CreateVersion7(), Now.AddMinutes(-1), Guid.NewGuid());
        await using (var scope = host.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IPaymentsOutbox>().Enqueue(message);
            await scope.ServiceProvider.GetRequiredService<IPaymentsUnitOfWork>().SaveChangesAsync(default);
        }

        var meterFactory = host.Services.GetRequiredService<IMeterFactory>();
        using var dispatched = new MetricCollector<long>(meterFactory, "Slotify.Payments", "slotify.payments.outbox_dispatched");
        using var pending = new MetricCollector<long>(meterFactory, "Slotify.Payments", "slotify.payments.outbox_pending");
        using var dead = new MetricCollector<long>(meterFactory, "Slotify.Payments", "slotify.payments.outbox_dead");

        await Dispatcher(host).RunOnceAsync(default);
        pending.RecordObservableInstruments();

        Assert.Equal([message.MessageId], delivered);
        Assert.Equal([false, false], verifications);
        Assert.Equal(1, Assert.Single(dispatched.GetMeasurementSnapshot()).Value);
        Assert.Equal(1, pending.LastMeasurement!.Value);
        Assert.NotNull(dead.Instrument);
        await using var read = host.Services.CreateAsyncScope();
        var stored = await read.ServiceProvider.GetRequiredService<PaymentsDbContext>().Set<OutboxMessage>().SingleAsync();
        Assert.Equal((OutboxStatus.Processed, Now), (stored.Status, stored.ProcessedAt!.Value));
    }

    [Fact]
    public void The_payments_module_reads_its_settings_from_Payments_Outbox()
    {
        using var host = Build("Host=unused", ("Payments:Outbox:BatchSize", "3"));

        var options = host.Services.GetRequiredService<IOptionsMonitor<OutboxOptions>>().Get("Payments");

        Assert.NotNull(Dispatcher(host));
        Assert.True(options.Enabled);
        Assert.Equal(3, options.BatchSize);
    }

    private static OutboxDispatcher<PaymentsOutboxTransactions> Dispatcher(IHost host) =>
        host.Services.GetServices<IHostedService>().OfType<OutboxDispatcher<PaymentsOutboxTransactions>>().Single();

    private IHost Build(string connectionString, params (string Key, string Value)[] settings)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["ConnectionStrings:slotify"] = connectionString;
        foreach (var (key, value) in settings)
        {
            builder.Configuration[key] = value;
        }

        builder.AddPaymentsModule();
        builder.Services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
        builder.Services.AddSingleton(delivered);
        builder.Services.AddIntegrationEvent<PaymentsTestEvent>(PaymentsTestEvent.TypeName);
        builder.Services.AddIntegrationEventConsumer<PaymentsTestEvent, RecordingHandler>("payments.test");
        builder.Services.AddScoped<IPaymentsTransactions>(provider =>
            new RecordingTransactions(provider.GetRequiredService<PaymentsDbContext>(), verifications));
        return builder.Build();
    }

    private sealed class RecordingHandler(List<Guid> delivered) : IIntegrationEventHandler<PaymentsTestEvent>
    {
        public Task HandleAsync(PaymentsTestEvent message, CancellationToken cancellationToken)
        {
            delivered.Add(message.MessageId);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingTransactions(PaymentsDbContext context, List<bool> calls) : IPaymentsTransactions
    {
        public Task<Result<T>> ExecuteAsync<T>(
            Func<CancellationToken, Task<Result<T>>> work,
            Func<T, CancellationToken, Task<bool>>? verifySucceeded,
            CancellationToken cancellationToken)
        {
            calls.Add(verifySucceeded is not null);
            return ((IPaymentsTransactions)context).ExecuteAsync(work, verifySucceeded, cancellationToken);
        }
    }
}
