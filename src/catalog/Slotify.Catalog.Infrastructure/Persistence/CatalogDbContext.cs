using Microsoft.EntityFrameworkCore;
using Npgsql;
using OperationResult;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal sealed class CatalogDbContext(DbContextOptions<CatalogDbContext> options) : DbContext(options), ICatalogUnitOfWork
{
    public const string Schema = "catalog";

    public const string MigrationsHistoryTable = "__EFMigrationsHistory";

    public const string UniqueOwnerNameIndex = "ux_businesses_owner_name";

    public const string NameLengthCheck = "ck_businesses_name_length";

    public DbSet<Business> Businesses => Set<Business>();

    async Task<Result> ICatalogUnitOfWork.SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await SaveChangesAsync(cancellationToken);
            return Result.Success();
        }
        catch (DbUpdateException exception) when (IsBusinessNameTaken(exception))
        {
            ChangeTracker.Clear();
            return Result.Error(CatalogErrors.BusinessNameTaken);
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.HasPostgresExtension("citext");

        modelBuilder.Entity<Business>(business =>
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
        });
    }

    private static BusinessName ReadName(string value) =>
        BusinessName.Create(value).TryGetValue(out var name) ? name : throw new InvalidOperationException("Stored business name is invalid.");

    private static BusinessTimeZone ReadTimeZone(string value) =>
        BusinessTimeZone.Create(value).TryGetValue(out var timeZone) ? timeZone : throw new InvalidOperationException("Stored time zone is invalid.");

    private static bool IsBusinessNameTaken(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres
        && postgres.ConstraintName == UniqueOwnerNameIndex;
}
