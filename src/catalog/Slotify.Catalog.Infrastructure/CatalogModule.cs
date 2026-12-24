using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;
using Slotify.Catalog.Infrastructure.Persistence;

namespace Slotify.Catalog.Infrastructure;

public static class CatalogModule
{
    public const string ConnectionName = "slotify";

    public static IHostApplicationBuilder AddCatalogModule(this IHostApplicationBuilder builder)
    {
        TimeZoneSelfCheck.Run();

        builder.Services.AddCatalogApplication();

        builder.Services.AddDbContext<CatalogDbContext>((services, options) =>
            options.UseCatalogNpgsql(services.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionName)));
        // Retry is configured by UseCatalogNpgsql (ADR 0011); Aspire must not add a second strategy.
        builder.EnrichNpgsqlDbContext<CatalogDbContext>(settings => settings.DisableRetry = true);
        builder.Services.AddScoped<IBusinessRepository, BusinessRepository>();
        builder.Services.AddScoped<IBusinessOwnershipReader, BusinessOwnershipReader>();
        builder.Services.AddScoped<ISchedulingReader, SchedulingReader>();
        builder.Services.AddScoped<IOfferedServicesReader, OfferedServicesReader>();
        builder.Services.AddScoped<IServiceRepository, ServiceRepository>();
        builder.Services.AddScoped<IProfessionalRepository, ProfessionalRepository>();
        builder.Services.AddScoped<IWeeklyScheduleRepository, WeeklyScheduleRepository>();
        builder.Services.AddScoped<IDayOffRepository, DayOffRepository>();
        builder.Services.AddScoped<ICatalogUnitOfWork>(services => services.GetRequiredService<CatalogDbContext>());

        builder.Services.AddScoped<ICatalogTransactions>(services => services.GetRequiredService<CatalogDbContext>());

        return builder;
    }

    public static async Task MigrateCatalogModuleAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        await context.Database.MigrateAsync(cancellationToken);
    }
}
