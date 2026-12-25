using Microsoft.EntityFrameworkCore;
using Slotify.Booking.Application;

namespace Slotify.Booking.Infrastructure.Persistence;

internal static class BookingDbContextOptions
{
    public const int MaxRetryCount = 3;

    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(1);

    public static DbContextOptionsBuilder UseBookingNpgsql(
        this DbContextOptionsBuilder builder,
        string? connectionString,
        IBookingDeadlockRetryRecorder? recorder = null) =>
        builder.UseNpgsql(
            connectionString,
            npgsql =>
            {
                npgsql.MigrationsHistoryTable(BookingDbContext.MigrationsHistoryTable, BookingDbContext.Schema);
                npgsql.ExecutionStrategy(dependencies =>
                    new BookingExecutionStrategy(dependencies, MaxRetryCount, MaxRetryDelay, recorder));
            });
}
