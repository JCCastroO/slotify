using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OperationResult;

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
        {
            configuration.TypeEvaluator = type => type != typeof(PrepareDevPixPaymentHandler);
            configuration.RegisterServicesFromAssembly(typeof(AssemblyReference).Assembly);
        });
    }

    public static IServiceCollection AddPaymentsDevPix(this IServiceCollection services) =>
        services.AddTransient<IRequestHandler<PrepareDevPixPayment, Result<DevPixWebhook>>, PrepareDevPixPaymentHandler>();
}
