namespace Slotify.Booking.Application;

public sealed class IdempotencyKeyCleanupOptions
{
    public const string SectionName = "Booking:IdempotencyKeyCleanup";

    public TimeSpan Retention { get; set; } = TimeSpan.FromHours(24);

    public int BatchSize { get; set; } = 1000;

    public bool IsValid => Retention > TimeSpan.Zero && BatchSize > 0;
}

public interface IIdempotencyKeyCleanup
{
    Task<int> RunAsync(DateTimeOffset now, CancellationToken cancellationToken);
}

internal sealed class IdempotencyKeyCleanup(
    IIdempotencyKeys keys,
    IdempotencyKeyCleanupOptions options,
    BookingMetrics metrics) : IIdempotencyKeyCleanup
{
    public async Task<int> RunAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var cutoff = now - options.Retention;
        var total = 0;
        int deleted;
        do
        {
            deleted = await keys.DeleteCreatedBeforeAsync(cutoff, options.BatchSize, cancellationToken);
            total += deleted;
            metrics.IdempotencyKeysRemoved(deleted);
        }
        while (deleted > 0 && deleted >= options.BatchSize);

        return total;
    }
}
