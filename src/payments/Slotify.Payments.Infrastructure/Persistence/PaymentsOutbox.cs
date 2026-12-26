using Slotify.Payments.Application;
using Slotify.BuildingBlocks.Messaging;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;

namespace Slotify.Payments.Infrastructure.Persistence;

internal sealed class PaymentsOutbox(PaymentsDbContext context, OutboxWriter writer) : IPaymentsOutbox
{
    public void Enqueue(IIntegrationEvent integrationEvent) => writer.Enqueue(context, integrationEvent);
}
