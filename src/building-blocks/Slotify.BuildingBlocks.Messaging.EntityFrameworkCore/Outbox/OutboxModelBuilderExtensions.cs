using Microsoft.EntityFrameworkCore;

namespace Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;

public static class OutboxModelBuilderExtensions
{
    public static ModelBuilder ApplyOutbox(this ModelBuilder modelBuilder, string schema) =>
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration(schema));
}
