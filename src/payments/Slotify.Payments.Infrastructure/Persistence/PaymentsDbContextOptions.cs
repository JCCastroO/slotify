using Microsoft.EntityFrameworkCore;

namespace Slotify.Payments.Infrastructure.Persistence;

internal static class PaymentsDbContextOptions
{
    public static DbContextOptionsBuilder UsePaymentsNpgsql(this DbContextOptionsBuilder builder, string? connectionString) =>
        builder.UseNpgsql(
            connectionString,
            npgsql => npgsql.MigrationsHistoryTable(PaymentsDbContext.MigrationsHistoryTable, PaymentsDbContext.Schema));
}
