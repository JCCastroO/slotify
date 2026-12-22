using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal sealed class BusinessConfiguration : IEntityTypeConfiguration<Business>
{
    public const string UniqueOwnerNameIndex = "ux_businesses_owner_name";

    public const string NameLengthCheck = "ck_businesses_name_length";

    public void Configure(EntityTypeBuilder<Business> business)
    {
        business.ToTable("businesses", table => table.HasCheckConstraint(
            NameLengthCheck,
            $"char_length(name) BETWEEN 1 AND {BusinessName.MaxLength}"));
        business.HasKey(entity => entity.Id).HasName("pk_businesses");
        business.Property(entity => entity.Id).HasColumnName("id").ValueGeneratedNever();
        business.Property(entity => entity.OwnerId).HasColumnName("owner_id").IsRequired();
        business.Property(entity => entity.Name)
            .HasColumnName("name")
            .HasColumnType("citext")
            .IsRequired()
            .HasConversion(
                name => name.Value,
                value => ReadName(value));
        business.Property(entity => entity.TimeZone)
            .HasColumnName("time_zone")
            .HasMaxLength(BusinessTimeZone.MaxLength)
            .IsRequired()
            .HasConversion(
                timeZone => timeZone.Value,
                value => ReadTimeZone(value));
        business.HasIndex(entity => new { entity.OwnerId, entity.Name })
            .IsUnique()
            .HasDatabaseName(UniqueOwnerNameIndex);
    }

    private static BusinessName ReadName(string value) =>
        BusinessName.Create(value).TryGetValue(out var name) ? name : throw new InvalidOperationException("Stored business name is invalid.");

    private static BusinessTimeZone ReadTimeZone(string value) =>
        BusinessTimeZone.Create(value).TryGetValue(out var timeZone) ? timeZone : throw new InvalidOperationException("Stored time zone is invalid.");
}
