using Slotify.BuildingBlocks.Messaging;

namespace Slotify.Payments.Application;

public interface IPaymentsOutbox
{
    void Enqueue(IIntegrationEvent integrationEvent);
}
