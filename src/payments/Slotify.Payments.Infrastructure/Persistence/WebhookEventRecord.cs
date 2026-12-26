namespace Slotify.Payments.Infrastructure.Persistence;

internal sealed class WebhookEventRecord
{
    public string EventId { get; set; } = string.Empty;

    public string Txid { get; set; } = string.Empty;

    public DateTimeOffset ReceivedAt { get; set; }

    public DateTimeOffset? ProcessedAt { get; set; }
}
