namespace Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Inbox;

internal sealed class InboxMessage
{
    private InboxMessage()
    {
    }

    public Guid MessageId { get; private set; }

    public string Consumer { get; private set; } = string.Empty;

    public DateTimeOffset ProcessedAt { get; private set; }
}
