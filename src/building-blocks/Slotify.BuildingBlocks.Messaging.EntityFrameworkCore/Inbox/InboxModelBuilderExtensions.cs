using Microsoft.EntityFrameworkCore;

namespace Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Inbox;

public static class InboxModelBuilderExtensions
{
    public static ModelBuilder ApplyInbox(this ModelBuilder modelBuilder, string schema) =>
        modelBuilder.ApplyConfiguration(new InboxMessageConfiguration(schema));
}
