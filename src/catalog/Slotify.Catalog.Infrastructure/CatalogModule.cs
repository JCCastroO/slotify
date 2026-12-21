using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Slotify.Catalog.Infrastructure.Persistence;

namespace Slotify.Catalog.Infrastructure;

public static class CatalogModule
{
    public const string ConnectionName = "slotify";

    public static IHostApplicationBuilder AddCatalogModule(this IHostApplicationBuilder builder)
    {
        builder.Services.AddDbContext<CatalogDbContext>((services, options) =>
            options.UseCatalogNpgsql(services.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionName)));
        builder.EnrichNpgsqlDbContext<CatalogDbContext>();

        return builder;
    }

    public static async Task MigrateCatalogModuleAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        await context.Database.MigrateAsync(cancellationToken);
    }
}
