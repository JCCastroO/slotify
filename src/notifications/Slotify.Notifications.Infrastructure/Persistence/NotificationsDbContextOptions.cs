using Microsoft.EntityFrameworkCore;

namespace Slotify.Notifications.Infrastructure.Persistence;

internal static class NotificationsDbContextOptions
{
    public static DbContextOptionsBuilder UseNotificationsNpgsql(this DbContextOptionsBuilder builder, string? connectionString) =>
        builder.UseNpgsql(
            connectionString,
            npgsql => npgsql.MigrationsHistoryTable(NotificationsDbContext.MigrationsHistoryTable, NotificationsDbContext.Schema));
}
