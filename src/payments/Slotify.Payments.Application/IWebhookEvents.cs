namespace Slotify.Payments.Application;

public interface IWebhookEvents
{
    Task<bool> TryRecordAsync(string eventId, string txid, DateTimeOffset receivedAt, CancellationToken cancellationToken);

    Task<bool> IsProcessedAsync(string eventId, CancellationToken cancellationToken);

    Task<bool> MarkProcessedAsync(string eventId, DateTimeOffset processedAt, CancellationToken cancellationToken);
}
