namespace Slotify.Booking.Infrastructure.Persistence;

internal sealed class IdempotencyKeyRecord
{
    public Guid ClientId { get; set; }

    public string Key { get; set; } = string.Empty;

    public byte[] RequestHash { get; set; } = [];

    public string? ResponseBody { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
