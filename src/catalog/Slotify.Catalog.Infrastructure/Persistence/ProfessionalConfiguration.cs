using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal sealed class ProfessionalConfiguration : IEntityTypeConfiguration<Professional>
{
    public const string NameLengthCheck = "ck_professionals_name_length";

    public void Configure(EntityTypeBuilder<Professional> professional)
    {
        professional.ToTable("professionals", table =>
            table.HasCheckConstraint(NameLengthCheck, $"char_length(name) BETWEEN 1 AND {ProfessionalName.MaxLength}"));
        professional.HasKey(entity => entity.Id).HasName("pk_professionals");
        professional.HasAlternateKey(entity => new { entity.BusinessId, entity.Id }).HasName("ak_professionals_business_id");
        professional.Property(entity => entity.Id).HasColumnName("id").ValueGeneratedNever();
        professional.Property(entity => entity.BusinessId).HasColumnName("business_id").IsRequired();
        professional.Property(entity => entity.Name)
            .HasColumnName("name")
            .HasColumnType("text")
            .IsRequired()
            .HasConversion(
                name => name.Value,
                value => ReadName(value));
        professional.Property(entity => entity.IsActive)
            .HasColumnName("is_active")
            .IsRequired()
            .HasDefaultValue(true);
        professional.HasMany<ProfessionalService>("_services")
            .WithOne()
            .HasForeignKey(link => new { link.BusinessId, link.ProfessionalId })
            .HasPrincipalKey(entity => new { entity.BusinessId, entity.Id })
            .HasConstraintName("fk_professional_services_professionals")
            .OnDelete(DeleteBehavior.Cascade);
        professional.Navigation("_services").UsePropertyAccessMode(PropertyAccessMode.Field);
        professional.HasOne<Business>()
            .WithMany()
            .HasForeignKey(entity => entity.BusinessId)
            .HasConstraintName("fk_professionals_businesses")
            .OnDelete(DeleteBehavior.Restrict);
    }

    private static ProfessionalName ReadName(string value) =>
        ProfessionalName.Create(value).TryGetValue(out var name) ? name : throw new InvalidOperationException("Stored professional name is invalid.");
}
