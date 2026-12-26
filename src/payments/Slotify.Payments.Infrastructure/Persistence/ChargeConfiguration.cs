using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Slotify.Payments.Domain;

namespace Slotify.Payments.Infrastructure.Persistence;

internal sealed class ChargeConfiguration : IEntityTypeConfiguration<Charge>
{
    public const string BookingIdIndex = "ux_charges_booking_id";

    public const string TxidIndex = "ux_charges_txid";

    public const string AmountCheck = "ck_charges_amount";

    public const string StatusCheck = "ck_charges_status";

    public const string VersionCheck = "ck_charges_version";

    public const string PaidCheck = "ck_charges_paid";

    private const int TxidColumnLength = 35;

    public void Configure(EntityTypeBuilder<Charge> charge)
    {
        var statusList = string.Join(", ", Enum.GetValues<ChargeStatus>().Select(status => $"'{ToText(status)}'"));
        var maxAmount = DepositCalculator.For(DepositCalculator.MaxPriceInCents);
        charge.ToTable("charges", table =>
        {
            table.HasCheckConstraint(AmountCheck, $"amount_in_cents > 0 AND amount_in_cents <= {maxAmount}");
            table.HasCheckConstraint(StatusCheck, $"status IN ({statusList})");
            table.HasCheckConstraint(VersionCheck, "version >= 1");
            table.HasCheckConstraint(
                PaidCheck,
                $"(status IN ('{ToText(ChargeStatus.Paid)}', '{ToText(ChargeStatus.Refunded)}')) = (paid_at IS NOT NULL)");
        });
        charge.HasKey(entity => entity.Id).HasName("pk_charges");
        charge.Property(entity => entity.Id).HasColumnName("id").ValueGeneratedNever();
        charge.Property(entity => entity.BookingId).HasColumnName("booking_id").IsRequired();
        charge.Property(entity => entity.Txid).HasColumnName("txid").HasMaxLength(TxidColumnLength).IsRequired();
        charge.Property(entity => entity.PixCode).HasColumnName("pix_code").HasMaxLength(Charge.PixCodeMaxLength).IsRequired();
        charge.Property(entity => entity.AmountInCents).HasColumnName("amount_in_cents").IsRequired();
        charge.Property(entity => entity.Status)
            .HasColumnName("status")
            .HasColumnType("text")
            .IsRequired()
            .HasConversion(status => ToText(status), text => FromText(text));
        charge.Property(entity => entity.ExpiresAt).HasColumnName("expires_at").HasColumnType("timestamptz").IsRequired();
        charge.Property(entity => entity.PaidAt).HasColumnName("paid_at").HasColumnType("timestamptz");
        charge.Property(entity => entity.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        charge.Property(entity => entity.Version).HasColumnName("version").IsRequired().IsConcurrencyToken();
        charge.HasIndex(entity => entity.BookingId).IsUnique().HasDatabaseName(BookingIdIndex);
        charge.HasIndex(entity => entity.Txid).IsUnique().HasDatabaseName(TxidIndex);
    }

    private static string ToText(ChargeStatus status) => status switch
    {
        ChargeStatus.Pending => "pending",
        ChargeStatus.Paid => "paid",
        ChargeStatus.AmountMismatch => "amount_mismatch",
        ChargeStatus.Refunded => "refunded",
        _ => throw new ArgumentOutOfRangeException(nameof(status)),
    };

    private static ChargeStatus FromText(string text) => text switch
    {
        "pending" => ChargeStatus.Pending,
        "paid" => ChargeStatus.Paid,
        "amount_mismatch" => ChargeStatus.AmountMismatch,
        "refunded" => ChargeStatus.Refunded,
        _ => throw new InvalidOperationException("Stored charge status is invalid."),
    };
}
