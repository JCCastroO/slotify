using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Slotify.Booking.Infrastructure.Persistence;

internal sealed class IdempotencyKeyConfiguration : IEntityTypeConfiguration<IdempotencyKeyRecord>
{
    public const string KeyLengthCheck = "ck_idempotency_keys_key_length";

    public const string KeyCharsetCheck = "ck_idempotency_keys_key_charset";

    public const string RequestHashCheck = "ck_idempotency_keys_request_hash_length";

    public const string CreatedAtIndex = "ix_idempotency_keys_created_at";

    public void Configure(EntityTypeBuilder<IdempotencyKeyRecord> record)
    {
        record.ToTable("idempotency_keys", table =>
        {
            table.HasCheckConstraint(KeyLengthCheck, "char_length(key) BETWEEN 1 AND 100");
            table.HasCheckConstraint(KeyCharsetCheck, "key ~ '^[!-~]+$'");
            table.HasCheckConstraint(RequestHashCheck, "octet_length(request_hash) = 32");
        });
        record.HasKey(entity => new { entity.ClientId, entity.Key }).HasName("pk_idempotency_keys");
        record.Property(entity => entity.ClientId).HasColumnName("client_id");
        record.Property(entity => entity.Key).HasColumnName("key").HasColumnType("text");
        record.Property(entity => entity.RequestHash).HasColumnName("request_hash").HasColumnType("bytea").IsRequired();
        record.Property(entity => entity.ResponseBody).HasColumnName("response_body").HasColumnType("jsonb");
        record.Property(entity => entity.CreatedAt)
            .HasColumnName("created_at")
            .HasColumnType("timestamptz")
            .HasDefaultValueSql("now()")
            .ValueGeneratedOnAdd();
        record.HasIndex(entity => entity.CreatedAt).HasDatabaseName(CreatedAtIndex);
    }
}
