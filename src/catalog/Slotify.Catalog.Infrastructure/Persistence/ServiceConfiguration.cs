using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.ValueGeneration;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal sealed class ServiceConfiguration : IEntityTypeConfiguration<Service>
{
    public const string UniqueBusinessNameIndex = "ux_services_business_name";

    public const string NameLengthCheck = "ck_services_name_length";

    public const string DurationCheck = "ck_services_duration";

    public const string PriceCheck = "ck_services_price";

    public const string CurrencyCheck = "ck_services_currency";

    private const string CurrencyProperty = "Currency";

    public void Configure(EntityTypeBuilder<Service> service)
    {
        service.ToTable("services", table =>
        {
            table.HasCheckConstraint(NameLengthCheck, $"char_length(name) BETWEEN 1 AND {ServiceName.MaxLength}");
            table.HasCheckConstraint(
                DurationCheck,
                $"duration_minutes BETWEEN {ServiceDuration.MinMinutes} AND {ServiceDuration.MaxMinutes} AND duration_minutes % {ServiceDuration.StepMinutes} = 0");
            table.HasCheckConstraint(PriceCheck, $"price_in_cents BETWEEN 0 AND {ServicePrice.MaxInCents}");
            table.HasCheckConstraint(CurrencyCheck, $"currency = '{ServicePrice.BrazilianReal}'");
        });
        service.HasKey(entity => entity.Id).HasName("pk_services");
        service.HasAlternateKey(entity => new { entity.BusinessId, entity.Id }).HasName("ak_services_business_id");
        service.Property(entity => entity.Id).HasColumnName("id").ValueGeneratedNever();
        service.Property(entity => entity.BusinessId).HasColumnName("business_id").IsRequired();
        service.Property(entity => entity.Name)
            .HasColumnName("name")
            .HasColumnType("citext")
            .IsRequired()
            .HasConversion(
                name => name.Value,
                value => ReadName(value));
        service.Property(entity => entity.Duration)
            .HasColumnName("duration_minutes")
            .IsRequired()
            .HasConversion(
                duration => duration.Minutes,
                value => ReadDuration(value));
        service.Property(entity => entity.Price)
            .HasColumnName("price_in_cents")
            .IsRequired()
            .HasConversion(
                price => price.InCents,
                value => ReadPrice(value));
        service.Property(entity => entity.IsActive)
            .HasColumnName("is_active")
            .IsRequired()
            .HasDefaultValue(true);
        service.Property<string>(CurrencyProperty)
            .HasColumnName("currency")
            .HasColumnType("char(3)")
            .IsRequired()
            .HasValueGenerator<BrazilianRealGenerator>()
            .ValueGeneratedOnAdd();
        service.HasOne<Business>()
            .WithMany()
            .HasForeignKey(entity => entity.BusinessId)
            .HasConstraintName("fk_services_businesses")
            .OnDelete(DeleteBehavior.Restrict);
        service.HasIndex(entity => new { entity.BusinessId, entity.Name })
            .IsUnique()
            .HasDatabaseName(UniqueBusinessNameIndex);
    }

    private static ServiceName ReadName(string value) =>
        ServiceName.Create(value).TryGetValue(out var name) ? name : throw new InvalidOperationException("Stored service name is invalid.");

    private static ServiceDuration ReadDuration(int value) =>
        ServiceDuration.Create(value).TryGetValue(out var duration) ? duration : throw new InvalidOperationException("Stored service duration is invalid.");

    private static ServicePrice ReadPrice(int value) =>
        ServicePrice.Create(value).TryGetValue(out var price) ? price : throw new InvalidOperationException("Stored service price is invalid.");

    private sealed class BrazilianRealGenerator : ValueGenerator<string>
    {
        public override bool GeneratesTemporaryValues => false;

        public override string Next(EntityEntry entry) => ServicePrice.BrazilianReal;
    }
}
