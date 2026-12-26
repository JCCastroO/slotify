using Slotify.BuildingBlocks.Messaging;

namespace Slotify.Booking.Application;

public interface IBookingOutbox
{
    void Enqueue(IIntegrationEvent integrationEvent);
}
