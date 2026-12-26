using System.Diagnostics.Metrics;

namespace Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Inbox;

internal sealed class InboxMetrics
{
    public const string ConsumerTag = "consumer";

    private readonly Counter<long> duplicatesSkipped;

    public InboxMetrics(IMeterFactory meterFactory, string module)
    {
        var meter = meterFactory.Create($"Slotify.{module}");
        duplicatesSkipped = meter.CreateCounter<long>(
            $"slotify.{module.ToLowerInvariant()}.inbox_duplicates_skipped",
            unit: "{message}",
            description: "Deliveries the inbox skipped because the consumer had already processed the message");
    }

    public void DuplicateSkipped(string consumer) =>
        duplicatesSkipped.Add(1, new KeyValuePair<string, object?>(ConsumerTag, consumer));
}
