using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;

namespace Slotify.BuildingBlocks.Messaging.EntityFrameworkCore;

public static class MessagingServiceCollectionExtensions
{
    public static IServiceCollection AddOutboxWriter(this IServiceCollection services)
    {
        GetOrAddRegistry(services);
        services.TryAddSingleton<OutboxWriter>();
        return services;
    }

    public static IServiceCollection AddIntegrationEvent<TEvent>(this IServiceCollection services, string typeName)
        where TEvent : IIntegrationEvent
    {
        GetOrAddRegistry(services).Register<TEvent>(typeName);
        return services;
    }

    // An instance, so a duplicate registration throws while the host is being built.
    private static IntegrationEventRegistry GetOrAddRegistry(IServiceCollection services)
    {
        var registry = services
            .Where(descriptor => !descriptor.IsKeyedService && descriptor.ServiceType == typeof(IntegrationEventRegistry))
            .Select(descriptor => descriptor.ImplementationInstance)
            .OfType<IntegrationEventRegistry>()
            .SingleOrDefault();
        if (registry is null)
        {
            registry = new IntegrationEventRegistry();
            services.AddSingleton(registry);
        }

        return registry;
    }
}
