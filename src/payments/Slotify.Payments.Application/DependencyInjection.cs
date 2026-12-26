using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Slotify.Payments.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddPaymentsApplication(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<PaymentsMetrics>();
        services.AddSingleton<IPixProvider, SimulatedPixProvider>();
        services.AddSingleton<PixWebhookSigner>();
        services.AddSingleton<IPixWebhookVerifier>(provider => provider.GetRequiredService<PixWebhookSigner>());
        return services.AddMediatR(configuration =>
            configuration.RegisterServicesFromAssembly(typeof(AssemblyReference).Assembly));
    }
}
