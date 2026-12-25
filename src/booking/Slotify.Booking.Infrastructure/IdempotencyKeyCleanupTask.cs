using Slotify.Booking.Application;
using Slotify.ServiceDefaults.Cleanup;

namespace Slotify.Booking.Infrastructure;

internal sealed class IdempotencyKeyCleanupTask(IIdempotencyKeyCleanup cleanup) : ICleanupTask
{
    public string Name => "booking.idempotency_keys";

    public Task<int> RunAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        cleanup.RunAsync(now, cancellationToken);
}
