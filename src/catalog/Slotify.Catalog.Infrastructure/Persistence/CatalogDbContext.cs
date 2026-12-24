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

    public DbSet<WorkingInterval> WorkingIntervals => Set<WorkingInterval>();

    public DbSet<DayOff> DaysOff => Set<DayOff>();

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

    Task<Result<T>> ICatalogTransactions.ExecuteAsync<T>(
        Func<CancellationToken, Task<Result<T>>> work,
        Func<T, CancellationToken, Task<bool>>? verifySucceeded,
        CancellationToken cancellationToken) =>
        Database.CreateExecutionStrategy().ExecuteAsync(
            new ExecutionState<T>(work, verifySucceeded),
            RunAttemptAsync,
            VerifyCommitAsync,
            cancellationToken);

    private async Task<Result<T>> RunAttemptAsync<T>(ExecutionState<T> state, CancellationToken cancellationToken)
    {
        ChangeTracker.Clear();
        await using var transaction = await Database.BeginTransactionAsync(cancellationToken);

        var result = await state.Work(cancellationToken);
        if (!result.IsSuccess)
        {
            await transaction.RollbackAsync(cancellationToken);
            ChangeTracker.Clear();
            return result;
        }

        state.Result = result;
        state.CommitFailed = true;
        await transaction.CommitAsync(cancellationToken);
        state.CommitFailed = false;
        return result;
    }

    private async Task<ExecutionResult<Result<T>>> VerifyCommitAsync<T>(ExecutionState<T> state, CancellationToken cancellationToken)
    {
        if (!state.CommitFailed || state.VerifySucceeded is null || !state.Result.TryGetValue(out var value))
        {
            return new ExecutionResult<Result<T>>(false, default);
        }

        ChangeTracker.Clear();
        var succeeded = await state.VerifySucceeded(value, cancellationToken);
        return new ExecutionResult<Result<T>>(succeeded, succeeded ? state.Result : default);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.HasPostgresExtension("citext");
        modelBuilder.HasPostgresExtension("btree_gist");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CatalogDbContext).Assembly);
    }

    private static bool TryGetConflict(DbUpdateException exception, out CatalogException conflict)
    {
        if (exception.InnerException is PostgresException postgres)
        {
            switch (postgres.SqlState)
            {
                case PostgresErrorCodes.UniqueViolation:
                    return UniqueViolationErrors.TryGet(postgres.ConstraintName, out conflict);
                case PostgresErrorCodes.ExclusionViolation:
                    return ExclusionViolationErrors.TryGet(postgres.ConstraintName, out conflict);
            }
        }

        conflict = null!;
        return false;
    }

    private sealed class ExecutionState<T>(
        Func<CancellationToken, Task<Result<T>>> work,
        Func<T, CancellationToken, Task<bool>>? verifySucceeded)
    {
        public Func<CancellationToken, Task<Result<T>>> Work => work;

        public Func<T, CancellationToken, Task<bool>>? VerifySucceeded => verifySucceeded;

        public Result<T> Result { get; set; }

        public bool CommitFailed { get; set; }
    }
}
