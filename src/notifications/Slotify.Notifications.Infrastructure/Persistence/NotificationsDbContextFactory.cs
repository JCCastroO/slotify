using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Slotify.Notifications.Infrastructure.Persistence;

internal sealed class NotificationsDbContextFactory : IDesignTimeDbContextFactory<NotificationsDbContext>
{
    private const string DesignTimeConnectionString =
        "Host=localhost;Database=slotify;Username=postgres;Password=design-time-only";

    public NotificationsDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<NotificationsDbContext>();
        builder.UseNotificationsNpgsql(DesignTimeConnectionString);

        return new NotificationsDbContext(builder.Options);
    }
}
