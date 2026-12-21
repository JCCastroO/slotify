using Microsoft.EntityFrameworkCore;

namespace Slotify.Identity.Infrastructure.Persistence;

internal static class IdentityDbContextOptions
{
    public static DbContextOptionsBuilder UseIdentityNpgsql(this DbContextOptionsBuilder builder, string? connectionString) =>
        builder.UseNpgsql(
            connectionString,
            npgsql => npgsql.MigrationsHistoryTable(IdentityDbContext.MigrationsHistoryTable, IdentityDbContext.Schema));
}
