using Microsoft.EntityFrameworkCore;

namespace Slotify.Payments.Infrastructure.Persistence;

internal static class PaymentsDbContextOptions
{
    public const int MaxRetryCount = 3;

    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(1);

    public static DbContextOptionsBuilder UsePaymentsNpgsql(this DbContextOptionsBuilder builder, string? connectionString) =>
        builder.UseNpgsql(
            connectionString,
            npgsql =>
            {
                npgsql.MigrationsHistoryTable(PaymentsDbContext.MigrationsHistoryTable, PaymentsDbContext.Schema);
                npgsql.EnableRetryOnFailure(MaxRetryCount, MaxRetryDelay, errorCodesToAdd: null);
            });
}
