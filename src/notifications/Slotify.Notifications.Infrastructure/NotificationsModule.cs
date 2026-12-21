using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Slotify.Notifications.Infrastructure.Persistence;

namespace Slotify.Notifications.Infrastructure;

public static class NotificationsModule
{
    public const string ConnectionName = "slotify";

    public static IHostApplicationBuilder AddNotificationsModule(this IHostApplicationBuilder builder)
    {
        builder.Services.AddDbContext<NotificationsDbContext>((services, options) =>
            options.UseNotificationsNpgsql(services.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionName)));
        builder.EnrichNpgsqlDbContext<NotificationsDbContext>();

        return builder;
    }

    public static async Task MigrateNotificationsModuleAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<NotificationsDbContext>();
        await context.Database.MigrateAsync(cancellationToken);
    }
}
