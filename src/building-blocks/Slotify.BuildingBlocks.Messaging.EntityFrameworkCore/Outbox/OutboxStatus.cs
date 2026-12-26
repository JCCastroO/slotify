namespace Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;

internal enum OutboxStatus
{
    Pending,
    Processed,
    Dead,
}
