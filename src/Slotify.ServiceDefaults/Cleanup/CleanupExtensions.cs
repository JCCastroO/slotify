using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Slotify.ServiceDefaults.Cleanup;

public static class CleanupExtensions
{
    public static IServiceCollection AddCleanupTask<TTask>(this IServiceCollection services)
        where TTask : class, ICleanupTask
    {
        services.AddOptions<CleanupOptions>()
            .BindConfiguration(CleanupOptions.SectionName)
            .Validate(options => options.IsValid, "Cleanup:Interval must be greater than zero.")
            .ValidateOnStart();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, CleanupService>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ICleanupTask, TTask>());
        return services;
    }
}
