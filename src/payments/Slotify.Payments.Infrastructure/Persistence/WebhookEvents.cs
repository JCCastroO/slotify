using Microsoft.EntityFrameworkCore;
using Slotify.Payments.Application;

namespace Slotify.Payments.Infrastructure.Persistence;

internal sealed class WebhookEvents(PaymentsDbContext context) : IWebhookEvents
{
    public async Task<bool> TryRecordAsync(string eventId, string txid, DateTimeOffset receivedAt, CancellationToken cancellationToken)
    {
        var receivedAtUtc = receivedAt.ToUniversalTime();
        var inserted = await context.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO payments.webhook_events (event_id, txid, received_at)
            VALUES ({eventId}, {txid}, {receivedAtUtc})
            ON CONFLICT (event_id) DO NOTHING
            """,
            cancellationToken);
        return inserted == 1;
    }

    public Task<bool> IsProcessedAsync(string eventId, CancellationToken cancellationToken) =>
        context.WebhookEventRecords
            .AsNoTracking()
            .AnyAsync(record => record.EventId == eventId && record.ProcessedAt != null, cancellationToken);

    public async Task<bool> MarkProcessedAsync(string eventId, DateTimeOffset processedAt, CancellationToken cancellationToken)
    {
        var processedAtUtc = processedAt.ToUniversalTime();
        var updated = await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE payments.webhook_events
            SET processed_at = {processedAtUtc}
            WHERE event_id = {eventId} AND processed_at IS NULL
            """,
            cancellationToken);
        return updated == 1;
    }
}
