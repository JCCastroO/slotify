using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL;
using Slotify.Booking.Application;

namespace Slotify.Booking.Infrastructure.Persistence;

internal sealed class BookingExecutionStrategy(
    ExecutionStrategyDependencies dependencies,
    int maxRetryCount,
    TimeSpan maxRetryDelay,
    IBookingDeadlockRetryRecorder? recorder)
    : NpgsqlRetryingExecutionStrategy(dependencies, maxRetryCount, maxRetryDelay, errorCodesToAdd: null)
{
    private bool deadlockPending;

    protected override bool ShouldRetryOn(Exception? exception)
    {
        var retry = base.ShouldRetryOn(exception);
        deadlockPending = retry && exception is PostgresException { SqlState: PostgresErrorCodes.DeadlockDetected };
        return retry;
    }

    protected override void OnRetry()
    {
        base.OnRetry();
        if (deadlockPending)
        {
            deadlockPending = false;
            recorder?.DeadlockRetried();
        }
    }
}
