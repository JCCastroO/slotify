using Microsoft.Extensions.DependencyInjection;

namespace Slotify.Payments.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddPaymentsApplication(this IServiceCollection services)
    {
        services.AddSingleton<PaymentsMetrics>();
        return services;
    }
}
