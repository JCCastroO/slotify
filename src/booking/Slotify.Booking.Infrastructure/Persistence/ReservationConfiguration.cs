using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Slotify.Booking.Domain;

namespace Slotify.Booking.Infrastructure.Persistence;

internal sealed class ReservationConfiguration : IEntityTypeConfiguration<Reservation>
{
    public const string PeriodCheck = "ck_bookings_period";

    public const string StatusCheck = "ck_bookings_status";

    public const string CurrencyCheck = "ck_bookings_currency";

    public const string CancellationCheck = "ck_bookings_cancellation";

    public const string ExpiresAtCheck = "ck_bookings_expires_at";

    public const string PendingExpiresAtIndex = "ix_bookings_pending_expires_at";

    public const string ProfessionalStartsAtIndex = "ix_bookings_professional_id_starts_at";

    public const string ClientStartsAtIndex = "ix_bookings_client_id_starts_at";

    public const string BusinessStartsAtIndex = "ix_bookings_business_id_starts_at";

    private const int ServiceNameMaxLength = 100;

    private const string BrazilianReal = "BRL";

    public void Configure(EntityTypeBuilder<Reservation> reservation)
    {
        var statusList = string.Join(", ", Enum.GetValues<ReservationStatus>().Select(status => $"'{ToText(status)}'"));
        reservation.ToTable("bookings", table =>
        {
            table.HasCheckConstraint(PeriodCheck, "ends_at > starts_at");
            table.HasCheckConstraint(StatusCheck, $"status IN ({statusList})");
            table.HasCheckConstraint(CurrencyCheck, $"currency = '{BrazilianReal}'");
            table.HasCheckConstraint(
                CancellationCheck,
                $"(status = '{ToText(ReservationStatus.Cancelled)}') = (cancelled_at IS NOT NULL AND cancelled_by IS NOT NULL) AND ((cancelled_at IS NULL) = (cancelled_by IS NULL))");
            table.HasCheckConstraint(
                ExpiresAtCheck,
                $"status <> '{ToText(ReservationStatus.Pending)}' OR expires_at IS NOT NULL");
        });
        reservation.HasKey(entity => entity.Id).HasName("pk_bookings");
        reservation.Property(entity => entity.Id).HasColumnName("id").ValueGeneratedNever();
        reservation.Property(entity => entity.BusinessId).HasColumnName("business_id").IsRequired();
        reservation.Property(entity => entity.ProfessionalId).HasColumnName("professional_id").IsRequired();
        reservation.Property(entity => entity.ServiceId).HasColumnName("service_id").IsRequired();
        reservation.Property(entity => entity.ClientId).HasColumnName("client_id").IsRequired();
        reservation.Property(entity => entity.StartsAt).HasColumnName("starts_at").HasColumnType("timestamptz").IsRequired();
        reservation.Property(entity => entity.EndsAt).HasColumnName("ends_at").HasColumnType("timestamptz").IsRequired();
        reservation.Property(entity => entity.ServiceName).HasColumnName("service_name").HasMaxLength(ServiceNameMaxLength).IsRequired();
        reservation.Property(entity => entity.DurationMinutes).HasColumnName("duration_minutes").IsRequired();
        reservation.Property(entity => entity.PriceInCents).HasColumnName("price_in_cents").IsRequired();
        reservation.Property(entity => entity.Currency).HasColumnName("currency").HasColumnType("char(3)").IsRequired();
        reservation.Property(entity => entity.Status)
            .HasColumnName("status")
            .HasColumnType("text")
            .IsRequired()
            .HasConversion(status => ToText(status), text => FromText(text));
        reservation.Property(entity => entity.Version).HasColumnName("version").IsRequired().IsConcurrencyToken();
        reservation.Property(entity => entity.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        reservation.Property(entity => entity.CancelledAt).HasColumnName("cancelled_at").HasColumnType("timestamptz");
        reservation.Property(entity => entity.CancelledBy).HasColumnName("cancelled_by").HasColumnType("uuid");
        reservation.Property(entity => entity.ExpiresAt).HasColumnName("expires_at").HasColumnType("timestamptz");
        reservation.HasIndex(entity => new { entity.ProfessionalId, entity.StartsAt }).HasDatabaseName(ProfessionalStartsAtIndex);
        reservation.HasIndex(entity => new { entity.ClientId, entity.StartsAt }).HasDatabaseName(ClientStartsAtIndex);
        reservation.HasIndex(entity => new { entity.BusinessId, entity.StartsAt }).HasDatabaseName(BusinessStartsAtIndex);
        reservation.HasIndex(entity => entity.ExpiresAt)
            .HasDatabaseName(PendingExpiresAtIndex)
            .HasFilter($"status = '{ToText(ReservationStatus.Pending)}'");
    }

    private static string ToText(ReservationStatus status) => status switch
    {
        ReservationStatus.Pending => "pending",
        ReservationStatus.Confirmed => "confirmed",
        ReservationStatus.Cancelled => "cancelled",
        ReservationStatus.Expired => "expired",
        _ => throw new ArgumentOutOfRangeException(nameof(status)),
    };

    private static ReservationStatus FromText(string text) => text switch
    {
        "pending" => ReservationStatus.Pending,
        "confirmed" => ReservationStatus.Confirmed,
        "cancelled" => ReservationStatus.Cancelled,
        "expired" => ReservationStatus.Expired,
        _ => throw new InvalidOperationException("Stored reservation status is invalid."),
    };
}
