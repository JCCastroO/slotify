namespace Slotify.BuildingBlocks.Messaging;

public interface IIntegrationEvent
{
    Guid MessageId { get; }

    DateTimeOffset OccurredAt { get; }
}
