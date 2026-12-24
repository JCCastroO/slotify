using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal sealed class DayOffConfiguration : IEntityTypeConfiguration<DayOff>
{
    public const string RangeCheck = "ck_days_off_range";

    public const string NoOverlapConstraint = "ex_days_off_no_overlap";

    public void Configure(EntityTypeBuilder<DayOff> dayOff)
    {
        dayOff.ToTable("days_off", table =>
            table.HasCheckConstraint(RangeCheck, "start_date <= end_date AND end_date - start_date <= 365"));
        dayOff.HasKey(entity => entity.Id).HasName("pk_days_off");
        dayOff.Property(entity => entity.Id).HasColumnName("id").ValueGeneratedNever();
        dayOff.Property(entity => entity.BusinessId).HasColumnName("business_id").IsRequired();
        dayOff.Property(entity => entity.ProfessionalId).HasColumnName("professional_id").IsRequired();
        dayOff.Property(entity => entity.StartDate).HasColumnName("start_date").HasColumnType("date").IsRequired();
        dayOff.Property(entity => entity.EndDate).HasColumnName("end_date").HasColumnType("date").IsRequired();
        dayOff.Ignore(entity => entity.Days);
        dayOff.HasIndex(entity => new { entity.BusinessId, entity.ProfessionalId })
            .HasDatabaseName("ix_days_off_business_professional");
        dayOff.HasOne<Professional>()
            .WithMany()
            .HasForeignKey(entity => new { entity.BusinessId, entity.ProfessionalId })
            .HasPrincipalKey(professional => new { professional.BusinessId, professional.Id })
            .HasConstraintName("fk_days_off_professionals")
            .OnDelete(DeleteBehavior.Cascade);
    }
}
