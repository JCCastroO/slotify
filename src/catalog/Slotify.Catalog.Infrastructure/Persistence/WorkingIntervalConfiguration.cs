using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal sealed class WorkingIntervalConfiguration : IEntityTypeConfiguration<WorkingInterval>
{
    public const string DayOfWeekCheck = "ck_working_intervals_day_of_week";

    public const string GridCheck = "ck_working_intervals_grid";

    public const string RangeCheck = "ck_working_intervals_range";

    public const string ProfessionalDayStartIndex = "ux_working_intervals_professional_day_start";

    public void Configure(EntityTypeBuilder<WorkingInterval> interval)
    {
        interval.ToTable("working_intervals", table =>
        {
            table.HasCheckConstraint(DayOfWeekCheck, "day_of_week BETWEEN 1 AND 7");
            table.HasCheckConstraint(
                GridCheck,
                "date_part('minute', start_time)::int % 5 = 0 AND date_part('second', start_time) = 0 " +
                "AND date_part('minute', end_time)::int % 5 = 0 AND date_part('second', end_time) = 0");
            table.HasCheckConstraint(RangeCheck, "start_time < end_time AND end_time <= '23:55'");
        });
        interval.HasKey(entity => entity.Id).HasName("pk_working_intervals");
        interval.Property(entity => entity.Id).HasColumnName("id").ValueGeneratedNever();
        interval.Property(entity => entity.BusinessId).HasColumnName("business_id").IsRequired();
        interval.Property(entity => entity.ProfessionalId).HasColumnName("professional_id").IsRequired();
        interval.Property(entity => entity.Day)
            .HasColumnName("day_of_week")
            .HasColumnType("smallint")
            .IsRequired()
            .HasConversion(
                day => (short)IsoDay.ToIso(day),
                iso => FromIso(iso));
        interval.Property(entity => entity.Start).HasColumnName("start_time").HasColumnType("time(0)").IsRequired();
        interval.Property(entity => entity.End).HasColumnName("end_time").HasColumnType("time(0)").IsRequired();
        interval.HasIndex(entity => new { entity.ProfessionalId, entity.Day, entity.Start })
            .IsUnique()
            .HasDatabaseName(ProfessionalDayStartIndex);
        interval.HasIndex(entity => new { entity.BusinessId, entity.ProfessionalId })
            .HasDatabaseName("ix_working_intervals_business_professional");
        interval.HasOne<Professional>()
            .WithMany()
            .HasForeignKey(entity => new { entity.BusinessId, entity.ProfessionalId })
            .HasPrincipalKey(professional => new { professional.BusinessId, professional.Id })
            .HasConstraintName("fk_working_intervals_professionals")
            .OnDelete(DeleteBehavior.Cascade);
    }

    private static DayOfWeek FromIso(short iso) =>
        IsoDay.TryFromIso(iso, out var day) ? day : throw new InvalidOperationException("Stored day of week is invalid.");
}
