namespace Slotify.Booking.Application;

public interface IBookingInbox
{
    Task<bool> TryAddAsync(Guid messageId, string consumer, CancellationToken cancellationToken);
}
