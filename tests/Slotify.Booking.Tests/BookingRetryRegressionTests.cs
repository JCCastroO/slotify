using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using OperationResult;
using Slotify.Booking.Application;
using Slotify.Booking.Domain;
using Slotify.Booking.Infrastructure.Persistence;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class BookingRetryRegressionTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Start = new(2030, 5, 6, 10, 0, 0, TimeSpan.FromHours(-3));
    private static readonly DateTimeOffset CreatedAt = new(2030, 5, 1, 9, 0, 0, TimeSpan.FromHours(2));

    private static PostgresException SerializationFailure() =>
        new("could not serialize access due to concurrent update", "ERROR", "ERROR", PostgresErrorCodes.SerializationFailure);

    private sealed class Faults
    {
        public bool FailNextLock { get; set; }

        public bool FailAfterNextCommit { get; set; }

        public int LockQueries { get; set; }

        public int TransactionsStarted { get; set; }
    }

    private sealed class LockInterceptor(Faults faults) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FOR NO KEY UPDATE", StringComparison.Ordinal))
            {
                faults.LockQueries++;
                if (faults.FailNextLock)
                {
                    faults.FailNextLock = false;
                    throw SerializationFailure();
                }
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class CommitInterceptor(Faults faults) : DbTransactionInterceptor
    {
        public override ValueTask<DbTransaction> TransactionStartedAsync(
            DbConnection connection,
            TransactionEndEventData eventData,
            DbTransaction result,
            CancellationToken cancellationToken = default)
        {
            faults.TransactionsStarted++;
            return base.TransactionStartedAsync(connection, eventData, result, cancellationToken);
        }

        public override Task TransactionCommittedAsync(
            DbTransaction transaction,
            TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (faults.FailAfterNextCommit)
            {
                faults.FailAfterNextCommit = false;
                throw SerializationFailure();
            }

            return base.TransactionCommittedAsync(transaction, eventData, cancellationToken);
        }
    }

    private static BookingDbContext NewContext(string connectionString, Faults? faults = null)
    {
        var builder = new DbContextOptionsBuilder<BookingDbContext>();
        builder.UseBookingNpgsql(connectionString);
        if (faults is not null)
        {
            builder.AddInterceptors(new LockInterceptor(faults), new CommitInterceptor(faults));
        }

        return new BookingDbContext(builder.Options);
    }

    private async Task<string> MigratedAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        return connectionString;
    }

    private static Reservation NewReservation() =>
        Reservation.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Start,
            new BookedService("Haircut", 45, 5000, "BRL"),
            CreatedAt);

    private static async Task<Result<Guid>> CreateAsync(BookingDbContext context, Counter attempts, bool verify)
    {
        IBookingTransactions transactions = context;
        return await transactions.ExecuteAsync(
            async ct =>
            {
                attempts.Value++;
                await new ReservationRepository(context).GetForUpdateAsync(Guid.NewGuid(), ct);
                var reservation = NewReservation();
                new ReservationRepository(context).Add(reservation);
                var saved = await ((IBookingUnitOfWork)context).SaveChangesAsync(ct);
                return saved.IsSuccess ? Result.Success(reservation.Id) : Result.Error<Guid>(saved.Exception!);
            },
            verify ? (id, ct) => context.Reservations.AsNoTracking().AnyAsync(item => item.Id == id, ct) : null,
            default);
    }

    private sealed class Counter
    {
        public int Value { get; set; }
    }

    private static async Task<long> CountAsync(string connectionString, string? where = null)
    {
        await using var context = NewContext(connectionString);
        await using var connection = context.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM booking.bookings" + (where is null ? "" : " WHERE " + where);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task Work_succeeds_with_one_row_when_the_first_lock_query_fails_transiently()
    {
        var connectionString = await MigratedAsync();
        var faults = new Faults { FailNextLock = true };
        var attempts = new Counter();
        await using var context = NewContext(connectionString, faults);

        var result = await CreateAsync(context, attempts, verify: true);

        Assert.True(result.IsSuccess);
        Assert.Equal(1L, await CountAsync(connectionString));
        Assert.Equal(2, attempts.Value);
        Assert.Equal(2, faults.LockQueries);
        Assert.Equal(2, faults.TransactionsStarted);
    }

    [Fact]
    public async Task Commit_unknown_calls_verifySucceeded_and_returns_the_same_id_with_one_row()
    {
        var connectionString = await MigratedAsync();
        var faults = new Faults { FailAfterNextCommit = true };
        var attempts = new Counter();
        await using var context = NewContext(connectionString, faults);

        var result = await CreateAsync(context, attempts, verify: true);

        Assert.True(result.TryGetValue(out var id));
        Assert.Equal(1L, await CountAsync(connectionString));
        Assert.Equal(1L, await CountAsync(connectionString, $"id = '{id}'"));
        Assert.Equal(1, attempts.Value);
        Assert.Equal(1, faults.TransactionsStarted);
    }

    [Fact]
    public async Task A_business_error_runs_the_work_once_and_rolls_back()
    {
        var connectionString = await MigratedAsync();
        var faults = new Faults();
        var attempts = new Counter();
        await using var context = NewContext(connectionString, faults);
        IBookingTransactions transactions = context;

        var result = await transactions.ExecuteAsync<Guid>(
            async ct =>
            {
                attempts.Value++;
                new ReservationRepository(context).Add(NewReservation());
                await context.SaveChangesAsync(ct);
                return Result.Error<Guid>(BookingErrors.SlotUnavailable);
            },
            null,
            default);

        Assert.Same(BookingErrors.SlotUnavailable, result.Exception);
        Assert.Equal(1, attempts.Value);
        Assert.Equal(1, faults.TransactionsStarted);
        Assert.Equal(0L, await CountAsync(connectionString));
    }
}
