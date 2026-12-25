namespace Slotify.Booking.Application;

public sealed record IdempotencyEntry(byte[] RequestHash, CreatedBooking? Response);

public interface IIdempotencyKeys
{
    Task<bool> TryInsertAsync(Guid clientId, string key, byte[] requestHash, CancellationToken cancellationToken);

    Task<IdempotencyEntry?> GetAsync(Guid clientId, string key, CancellationToken cancellationToken);

    Task SaveResponseAsync(Guid clientId, string key, CreatedBooking response, CancellationToken cancellationToken);

    Task<int> DeleteCreatedBeforeAsync(DateTimeOffset cutoff, int batchSize, CancellationToken cancellationToken);
}
