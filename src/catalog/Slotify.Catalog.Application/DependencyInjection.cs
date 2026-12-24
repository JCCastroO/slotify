using Microsoft.Extensions.DependencyInjection;
using Slotify.Catalog.Contracts;

namespace Slotify.Catalog.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddCatalogApplication(this IServiceCollection services)
    {
        services.AddSingleton<CatalogMetrics>();
        services.AddScoped<IBusinessOwnership, BusinessOwnership>();
        services.AddScoped<ISchedulingReadContract, SchedulingReadContract>();
        return services.AddMediatR(configuration =>
            configuration.RegisterServicesFromAssembly(typeof(AssemblyReference).Assembly));
    }
}
