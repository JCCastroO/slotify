using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;

public sealed class OutboxWriter(IntegrationEventRegistry registry)
{
    public void Enqueue(DbContext context, IIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var eventType = integrationEvent.GetType();
        var typeName = registry.GetTypeName(eventType);
        var payload = JsonSerializer.Serialize(integrationEvent, eventType, IntegrationEventJson.Options);
        context.Set<OutboxMessage>().Add(
            OutboxMessage.Pending(integrationEvent.MessageId, typeName, payload, integrationEvent.OccurredAt));
    }
}
