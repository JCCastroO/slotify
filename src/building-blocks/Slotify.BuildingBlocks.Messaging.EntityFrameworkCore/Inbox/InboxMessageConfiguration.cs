using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Inbox;

internal sealed class InboxMessageConfiguration(string schema) : IEntityTypeConfiguration<InboxMessage>
{
    public const string Table = "inbox_messages";

    public const string PrimaryKey = "pk_inbox_messages";

    public void Configure(EntityTypeBuilder<InboxMessage> message)
    {
        message.ToTable(Table, schema);
        message.HasKey(entity => new { entity.MessageId, entity.Consumer }).HasName(PrimaryKey);
        message.Property(entity => entity.MessageId).HasColumnName("message_id").ValueGeneratedNever();
        message.Property(entity => entity.Consumer).HasColumnName("consumer").HasMaxLength(IntegrationEventConsumer.MaxNameLength);
        message.Property(entity => entity.ProcessedAt).HasColumnName("processed_at").HasColumnType("timestamptz").IsRequired();
    }
}
