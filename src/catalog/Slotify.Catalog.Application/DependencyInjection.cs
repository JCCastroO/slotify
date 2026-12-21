using Microsoft.Extensions.DependencyInjection;

namespace Slotify.Catalog.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddCatalogApplication(this IServiceCollection services)
    {
        services.AddSingleton<CatalogMetrics>();
        return services.AddMediatR(configuration =>
            configuration.RegisterServicesFromAssembly(typeof(AssemblyReference).Assembly));
    }
}
