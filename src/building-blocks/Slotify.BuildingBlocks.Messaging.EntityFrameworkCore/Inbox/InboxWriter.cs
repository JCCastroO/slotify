using Microsoft.EntityFrameworkCore;

namespace Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Inbox;

internal sealed record InboxModule<TContext>(string Schema, InboxMetrics Metrics)
    where TContext : DbContext;

// Scoped, one per delivery, so that a rerun of the transaction is recognised.
public sealed class InboxWriter<TContext>
    where TContext : DbContext
{
    private readonly TContext context;
    private readonly TimeProvider time;
    private readonly InboxMetrics metrics;
    private readonly string insertSql;
    private readonly HashSet<(Guid MessageId, string Consumer)> attempted = [];

    internal InboxWriter(TContext context, InboxModule<TContext> module, TimeProvider time)
    {
        this.context = context;
        this.time = time;
        metrics = module.Metrics;
        insertSql =
            $$"""
            INSERT INTO {{module.Schema}}.{{InboxMessageConfiguration.Table}} (message_id, consumer, processed_at)
            VALUES ({0}, {1}, {2})
            ON CONFLICT DO NOTHING
            """;
    }

    public async Task<bool> TryAddAsync(Guid messageId, string consumer, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumer);
        if (context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("The inbox row must be added in the transaction of the consumer's work.");
        }

        var inserted = await context.Database.ExecuteSqlRawAsync(
            insertSql, [messageId, consumer, time.GetUtcNow().ToUniversalTime()], cancellationToken) > 0;

        // A rerun may find the row its own unknown commit wrote, or repeat a skip already counted.
        if (attempted.Add((messageId, consumer)) && !inserted)
        {
            metrics.DuplicateSkipped(consumer);
        }

        return inserted;
    }
}
