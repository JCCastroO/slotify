using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal sealed class ProfessionalServiceConfiguration : IEntityTypeConfiguration<ProfessionalService>
{
    public const string PrimaryKey = "pk_professional_services";

    public const string BusinessServiceIndex = "ix_professional_services_business_service";

    public void Configure(EntityTypeBuilder<ProfessionalService> link)
    {
        link.ToTable("professional_services");
        link.HasKey(entity => new { entity.ProfessionalId, entity.ServiceId }).HasName(PrimaryKey);
        link.Property(entity => entity.BusinessId).HasColumnName("business_id").IsRequired();
        link.Property(entity => entity.ProfessionalId).HasColumnName("professional_id").ValueGeneratedNever();
        link.Property(entity => entity.ServiceId).HasColumnName("service_id").ValueGeneratedNever();
        link.HasOne<Service>()
            .WithMany()
            .HasForeignKey(entity => new { entity.BusinessId, entity.ServiceId })
            .HasPrincipalKey(service => new { service.BusinessId, service.Id })
            .HasConstraintName("fk_professional_services_services")
            .OnDelete(DeleteBehavior.Restrict);
        link.HasIndex(entity => new { entity.BusinessId, entity.ProfessionalId })
            .HasDatabaseName("ix_professional_services_business_professional");
        link.HasIndex(entity => new { entity.BusinessId, entity.ServiceId }).HasDatabaseName(BusinessServiceIndex);
    }
}
