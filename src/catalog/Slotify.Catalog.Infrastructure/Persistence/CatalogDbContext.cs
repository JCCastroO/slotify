using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using OperationResult;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal sealed class CatalogDbContext(DbContextOptions<CatalogDbContext> options) : DbContext(options), ICatalogUnitOfWork, ICatalogTransactions
{
    public const string Schema = "catalog";

    public const string MigrationsHistoryTable = "__EFMigrationsHistory";

    public DbSet<Business> Businesses => Set<Business>();

    public DbSet<Service> Services => Set<Service>();

    public DbSet<Professional> Professionals => Set<Professional>();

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
        catch (DbUpdateConcurrencyException exception) when (exception.Entries.Count > 0 && exception.Entries.All(IsRemovedLink))
        {
            ChangeTracker.Clear();
            return Result.Error(CatalogErrors.ServiceAlreadyUnassigned);
        }
    }

    private static bool IsRemovedLink(EntityEntry entry) =>
        entry is { Entity: ProfessionalService, State: EntityState.Deleted };

    async Task<ICatalogTransaction> ICatalogTransactions.BeginAsync(CancellationToken cancellationToken) =>
        new CatalogTransaction(await Database.BeginTransactionAsync(cancellationToken));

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

    private sealed class CatalogTransaction(IDbContextTransaction transaction) : ICatalogTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken) => transaction.CommitAsync(cancellationToken);

        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }
}
