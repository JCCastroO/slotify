using Slotify.Booking.Application;
using Slotify.BuildingBlocks.Messaging;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;

namespace Slotify.Booking.Infrastructure.Persistence;

internal sealed class BookingOutbox(BookingDbContext context, OutboxWriter writer) : IBookingOutbox
{
    public void Enqueue(IIntegrationEvent integrationEvent) => writer.Enqueue(context, integrationEvent);
}
