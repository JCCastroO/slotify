using Slotify.Booking.Application;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Inbox;

namespace Slotify.Booking.Infrastructure.Persistence;

internal sealed class BookingInbox(InboxWriter<BookingDbContext> writer) : IBookingInbox
{
    public Task<bool> TryAddAsync(Guid messageId, string consumer, CancellationToken cancellationToken) =>
        writer.TryAddAsync(messageId, consumer, cancellationToken);
}
