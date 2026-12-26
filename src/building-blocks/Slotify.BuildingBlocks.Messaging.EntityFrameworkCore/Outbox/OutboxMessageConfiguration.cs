using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;

internal sealed class OutboxMessageConfiguration(string schema) : IEntityTypeConfiguration<OutboxMessage>
{
    public const string Table = "outbox_messages";

    public const string PrimaryKey = "pk_outbox_messages";

    public const string StatusCheck = "ck_outbox_messages_status";

    public const string DueIndex = "ix_outbox_messages_due";

    public void Configure(EntityTypeBuilder<OutboxMessage> message)
    {
        var statusList = string.Join(", ", Enum.GetValues<OutboxStatus>().Select(status => $"'{ToText(status)}'"));
        message.ToTable(Table, schema, table => table.HasCheckConstraint(StatusCheck, $"status IN ({statusList})"));
        message.HasKey(entity => entity.Id).HasName(PrimaryKey);
        message.Property(entity => entity.Id).HasColumnName("id").ValueGeneratedNever();
        message.Property(entity => entity.Type).HasColumnName("type").HasMaxLength(IntegrationEventRegistry.MaxTypeNameLength).IsRequired();
        message.Property(entity => entity.Payload).HasColumnName("payload").HasColumnType("jsonb").IsRequired();
        message.Property(entity => entity.OccurredAt).HasColumnName("occurred_at").HasColumnType("timestamptz").IsRequired();
        message.Property(entity => entity.Attempts).HasColumnName("attempts").IsRequired();
        message.Property(entity => entity.NextAttemptAt).HasColumnName("next_attempt_at").HasColumnType("timestamptz").IsRequired();
        message.Property(entity => entity.ProcessedAt).HasColumnName("processed_at").HasColumnType("timestamptz");
        message.Property(entity => entity.Status)
            .HasColumnName("status")
            .HasColumnType("text")
            .IsRequired()
            .HasConversion(status => ToText(status), text => FromText(text));
        message.Property(entity => entity.LastError).HasColumnName("last_error").HasMaxLength(OutboxError.MaxLength);
        message.HasIndex(entity => entity.NextAttemptAt)
            .HasDatabaseName(DueIndex)
            .HasFilter($"status = '{ToText(OutboxStatus.Pending)}'");
    }

    private static string ToText(OutboxStatus status) => status switch
    {
        OutboxStatus.Pending => "pending",
        OutboxStatus.Processed => "processed",
        OutboxStatus.Dead => "dead",
        _ => throw new ArgumentOutOfRangeException(nameof(status)),
    };

    private static OutboxStatus FromText(string text) => text switch
    {
        "pending" => OutboxStatus.Pending,
        "processed" => OutboxStatus.Processed,
        "dead" => OutboxStatus.Dead,
        _ => throw new InvalidOperationException("Stored outbox status is invalid."),
    };
}
