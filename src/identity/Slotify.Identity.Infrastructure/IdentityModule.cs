using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Slotify.Identity.Infrastructure.Persistence;

namespace Slotify.Identity.Infrastructure;

public static class IdentityModule
{
    public const string ConnectionName = "slotify";

    public static IHostApplicationBuilder AddIdentityModule(this IHostApplicationBuilder builder)
    {
        builder.Services.AddDbContext<IdentityDbContext>((services, options) =>
            options.UseIdentityNpgsql(services.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionName)));
        builder.EnrichNpgsqlDbContext<IdentityDbContext>();

        return builder;
    }

    public static async Task MigrateIdentityModuleAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await context.Database.MigrateAsync(cancellationToken);
    }
}
