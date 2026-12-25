using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Slotify.Booking.Application;

namespace Slotify.Booking.Infrastructure.Persistence;

internal sealed class IdempotencyKeys(BookingDbContext context) : IIdempotencyKeys
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<bool> TryInsertAsync(Guid clientId, string key, byte[] requestHash, CancellationToken cancellationToken)
    {
        var inserted = await context.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO booking.idempotency_keys (client_id, key, request_hash)
            VALUES ({clientId}, {key}, {requestHash})
            ON CONFLICT (client_id, key) DO NOTHING
            """,
            cancellationToken);
        return inserted == 1;
    }

    public async Task<IdempotencyEntry?> GetAsync(Guid clientId, string key, CancellationToken cancellationToken)
    {
        var row = await context.Database
            .SqlQuery<StoredEntry>(
                $"""
                SELECT request_hash AS "RequestHash", response_body::text AS "ResponseBody"
                FROM booking.idempotency_keys
                WHERE client_id = {clientId} AND key = {key}
                """)
            .SingleOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        var response = row.ResponseBody is null ? null : JsonSerializer.Deserialize<CreatedBooking>(row.ResponseBody, Json);
        return new IdempotencyEntry(row.RequestHash, response);
    }

    public async Task SaveResponseAsync(Guid clientId, string key, CreatedBooking response, CancellationToken cancellationToken)
    {
        var body = JsonSerializer.Serialize(response, Json);
        var updated = await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE booking.idempotency_keys
            SET response_body = {body}::jsonb
            WHERE client_id = {clientId} AND key = {key}
            """,
            cancellationToken);
        if (updated != 1)
        {
            throw new InvalidOperationException("The idempotency key row to save the response on was not found.");
        }
    }

    public async Task<int> DeleteCreatedBeforeAsync(DateTimeOffset cutoff, int batchSize, CancellationToken cancellationToken)
    {
        var utcCutoff = cutoff.ToUniversalTime();
        return await context.Database.ExecuteSqlAsync(
            $"""
            DELETE FROM booking.idempotency_keys
            WHERE ctid IN (
                SELECT ctid FROM booking.idempotency_keys
                WHERE created_at < {utcCutoff}
                ORDER BY created_at
                LIMIT {batchSize}
                FOR UPDATE SKIP LOCKED)
            """,
            cancellationToken);
    }

    private sealed record StoredEntry(byte[] RequestHash, string? ResponseBody);
}
