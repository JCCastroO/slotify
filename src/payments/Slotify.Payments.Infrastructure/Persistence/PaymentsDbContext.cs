using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using OperationResult;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Inbox;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;
using Slotify.Payments.Application;
using Slotify.Payments.Domain;

namespace Slotify.Payments.Infrastructure.Persistence;

internal sealed class PaymentsDbContext(DbContextOptions<PaymentsDbContext> options) : DbContext(options), IPaymentsUnitOfWork, IPaymentsTransactions
{
    public const string Schema = "payments";

    public const string MigrationsHistoryTable = "__EFMigrationsHistory";

    public DbSet<Charge> Charges => Set<Charge>();

    public DbSet<WebhookEventRecord> WebhookEventRecords => Set<WebhookEventRecord>();

    async Task<Result> IPaymentsUnitOfWork.SaveChangesAsync(CancellationToken cancellationToken)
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

    Task<Result<T>> IPaymentsTransactions.ExecuteAsync<T>(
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
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PaymentsDbContext).Assembly);
        modelBuilder.ApplyOutbox(Schema);
        modelBuilder.ApplyInbox(Schema);
    }

    private static bool TryGetConflict(DbUpdateException exception, out PaymentsException conflict)
    {
        if (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres)
        {
            return ConstraintViolationErrors.TryGet(postgres.ConstraintName, out conflict);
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
