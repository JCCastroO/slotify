using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;

internal sealed record OutboxClaim(IReadOnlyList<OutboxMessage> Messages, long Pending);

internal sealed class OutboxStore(string schema)
{
    // The materialized CTE keeps the limit; next_attempt_at becomes the lease and the claim token.
    private readonly string claimSql =
        $"""
        WITH due AS MATERIALIZED (
            SELECT id FROM {schema}.{OutboxMessageConfiguration.Table}
            WHERE status = 'pending' AND next_attempt_at <= @now AND type = ANY(@types)
            ORDER BY next_attempt_at, id LIMIT @batch_size
            FOR UPDATE SKIP LOCKED)
        UPDATE {schema}.{OutboxMessageConfiguration.Table} AS m SET next_attempt_at = @lease_end
        FROM due WHERE m.id = due.id RETURNING m.*
        """;

    public async Task<OutboxClaim> ClaimAsync(
        DbContext context,
        string[] types,
        int batchSize,
        DateTimeOffset now,
        DateTimeOffset leaseEnd,
        CancellationToken cancellationToken)
    {
        var pending = await context.Set<OutboxMessage>()
            .LongCountAsync(message => message.Status == OutboxStatus.Pending, cancellationToken);
        var claimed = await context.Set<OutboxMessage>()
            .FromSqlRaw(
                claimSql,
                new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now },
                new NpgsqlParameter("types", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = types },
                new NpgsqlParameter("batch_size", NpgsqlDbType.Integer) { Value = batchSize },
                new NpgsqlParameter("lease_end", NpgsqlDbType.TimestampTz) { Value = leaseEnd })
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        return new OutboxClaim([.. claimed.OrderBy(message => message.OccurredAt).ThenBy(message => message.Id)], pending);
    }

    public Task<int> MarkProcessedAsync(
        DbContext context, Guid id, DateTimeOffset token, DateTimeOffset processedAt, CancellationToken cancellationToken) =>
        context.Set<OutboxMessage>()
            .Where(message => message.Id == id && message.NextAttemptAt == token
                && (message.Status == OutboxStatus.Pending || message.Status == OutboxStatus.Processed))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(message => message.Status, OutboxStatus.Processed)
                    .SetProperty(message => message.ProcessedAt, processedAt),
                cancellationToken);

    public Task<int> MarkDeadAsync(
        DbContext context, Guid id, DateTimeOffset token, int attempts, string lastError, CancellationToken cancellationToken) =>
        context.Set<OutboxMessage>()
            .Where(message => message.Id == id && message.NextAttemptAt == token
                && (message.Status == OutboxStatus.Pending || message.Status == OutboxStatus.Dead))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(message => message.Status, OutboxStatus.Dead)
                    .SetProperty(message => message.Attempts, attempts)
                    .SetProperty(message => message.LastError, lastError),
                cancellationToken);

    public Task<int> MarkForRetryAsync(
        DbContext context,
        Guid id,
        DateTimeOffset token,
        int attempts,
        DateTimeOffset nextAttemptAt,
        string lastError,
        CancellationToken cancellationToken) =>
        context.Set<OutboxMessage>()
            .Where(message => message.Id == id && message.NextAttemptAt == token && message.Status == OutboxStatus.Pending)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(message => message.Attempts, attempts)
                    .SetProperty(message => message.NextAttemptAt, nextAttemptAt)
                    .SetProperty(message => message.LastError, lastError),
                cancellationToken);

    public Task<int> ReleaseAsync(
        DbContext context, Guid[] ids, DateTimeOffset token, DateTimeOffset now, CancellationToken cancellationToken) =>
        context.Set<OutboxMessage>()
            .Where(message => ids.Contains(message.Id) && message.Status == OutboxStatus.Pending && message.NextAttemptAt == token)
            .ExecuteUpdateAsync(set => set.SetProperty(message => message.NextAttemptAt, now), cancellationToken);
}
