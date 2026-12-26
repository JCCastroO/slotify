using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Slotify.Payments.Infrastructure.Persistence;

internal sealed class WebhookEventConfiguration : IEntityTypeConfiguration<WebhookEventRecord>
{
    public const string EventIdCheck = "ck_webhook_events_event_id";

    private const int EventIdMaxLength = 100;

    private const int TxidColumnLength = 35;

    public void Configure(EntityTypeBuilder<WebhookEventRecord> record)
    {
        record.ToTable("webhook_events", table =>
            table.HasCheckConstraint(EventIdCheck, "event_id ~ '^[!-~]+$'"));
        record.HasKey(entity => entity.EventId).HasName("pk_webhook_events");
        record.Property(entity => entity.EventId).HasColumnName("event_id").HasMaxLength(EventIdMaxLength);
        record.Property(entity => entity.Txid).HasColumnName("txid").HasMaxLength(TxidColumnLength).IsRequired();
        record.Property(entity => entity.ReceivedAt).HasColumnName("received_at").HasColumnType("timestamptz").IsRequired();
        record.Property(entity => entity.ProcessedAt).HasColumnName("processed_at").HasColumnType("timestamptz");
    }
}
