using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using OperationResult;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Inbox;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;
using Slotify.Booking.Application;
using Slotify.Booking.Domain;

namespace Slotify.Booking.Infrastructure.Persistence;

internal sealed class BookingDbContext(DbContextOptions<BookingDbContext> options) : DbContext(options), IBookingUnitOfWork, IBookingTransactions
{
    public const string Schema = "booking";

    public const string MigrationsHistoryTable = "__EFMigrationsHistory";

    public DbSet<Reservation> Reservations => Set<Reservation>();

    public DbSet<IdempotencyKeyRecord> IdempotencyKeyRecords => Set<IdempotencyKeyRecord>();

    async Task<Result> IBookingUnitOfWork.SaveChangesAsync(CancellationToken cancellationToken)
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

    Task<Result<T>> IBookingTransactions.ExecuteAsync<T>(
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
        modelBuilder.HasPostgresExtension("btree_gist");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(BookingDbContext).Assembly);
        modelBuilder.ApplyOutbox(Schema);
        modelBuilder.ApplyInbox(Schema);
    }

    private static bool TryGetConflict(DbUpdateException exception, out BookingException conflict)
    {
        if (exception.InnerException is PostgresException postgres
            && postgres.SqlState is PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ExclusionViolation)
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
