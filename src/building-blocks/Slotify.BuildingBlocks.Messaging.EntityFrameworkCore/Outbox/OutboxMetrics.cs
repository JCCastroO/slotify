using System.Diagnostics.Metrics;

namespace Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;

internal sealed class OutboxMetrics
{
    public const string TypeTag = "type";

    private readonly Counter<long> dispatched;

    private readonly Counter<long> dead;

    private long pending = -1;

    public OutboxMetrics(IMeterFactory meterFactory, string module)
    {
        var meter = meterFactory.Create($"Slotify.{module}");
        var prefix = $"slotify.{module.ToLowerInvariant()}.outbox_";
        meter.CreateObservableGauge(
            prefix + "pending",
            ObservePending,
            unit: "{message}",
            description: "Pending outbox messages, as counted by the last poll");
        dispatched = meter.CreateCounter<long>(
            prefix + "dispatched",
            unit: "{message}",
            description: "Outbox messages delivered to all their consumers");
        dead = meter.CreateCounter<long>(
            prefix + "dead",
            unit: "{message}",
            description: "Outbox messages given up after the last retry");
    }

    public void PendingCounted(long count) => Volatile.Write(ref pending, count);

    public void Dispatched(string type) => dispatched.Add(1, new KeyValuePair<string, object?>(TypeTag, type));

    public void Dead(string type) => dead.Add(1, new KeyValuePair<string, object?>(TypeTag, type));

    private IEnumerable<Measurement<long>> ObservePending()
    {
        var count = Volatile.Read(ref pending);
        return count < 0 ? [] : [new Measurement<long>(count)];
    }
}
