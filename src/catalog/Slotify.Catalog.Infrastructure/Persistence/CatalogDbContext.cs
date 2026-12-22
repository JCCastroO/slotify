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

    public DbSet<Business> Businesses => Set<Business>();

    public DbSet<Service> Services => Set<Service>();

    async Task<Result> ICatalogUnitOfWork.SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await SaveChangesAsync(cancellationToken);
            return Result.Success();
        }
        catch (DbUpdateException exception) when (TryGetConflict(exception, out var conflict))
        {
            ChangeTracker.Clear();
            return Result.Error(conflict);
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.HasPostgresExtension("citext");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CatalogDbContext).Assembly);
    }

    private static bool TryGetConflict(DbUpdateException exception, out CatalogException conflict)
    {
        if (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres)
        {
            return UniqueViolationErrors.TryGet(postgres.ConstraintName, out conflict);
        }

        conflict = null!;
        return false;
    }
}
