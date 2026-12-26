using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Inbox;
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

    public static IServiceCollection AddIntegrationEventConsumer<TEvent, THandler>(this IServiceCollection services, string name)
        where TEvent : IIntegrationEvent
        where THandler : class, IIntegrationEventHandler<TEvent>
    {
        var consumer = IntegrationEventConsumer.For<TEvent, THandler>(name);
        if (services.Any(descriptor => !descriptor.IsKeyedService
            && descriptor.ImplementationInstance is IntegrationEventConsumer registered
            && registered.Name == name))
        {
            throw new InvalidOperationException($"Integration event consumer '{name}' is already registered.");
        }

        services.TryAddScoped<THandler>();
        services.AddSingleton(consumer);
        return services;
    }

    public static IServiceCollection AddOutboxDispatcher<TTransactions>(
        this IServiceCollection services, string module, string schema)
        where TTransactions : class, IOutboxTransactions
    {
        var section = $"{module}:{OutboxOptions.SectionSuffix}";
        services.AddOptions<OutboxOptions>(module)
            .BindConfiguration(section)
            .Validate(
                options => options.IsValid,
                $"{section} needs PollInterval between 100 ms and 1 hour, BatchSize between 1 and {OutboxOptions.MaxBatchSize}, "
                + $"and LeaseDuration (at most 1 day) longer than a positive DeliveryTimeout plus {OutboxOptions.LeaseMargin.TotalSeconds} s.")
            .ValidateOnStart();
        GetOrAddRegistry(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<TTransactions>();
        services.AddSingleton(new OutboxModule<TTransactions>(module, schema));
        services.AddHostedService<OutboxDispatcher<TTransactions>>();
        return services;
    }

    public static IServiceCollection AddInbox<TContext>(this IServiceCollection services, string module, string schema)
        where TContext : DbContext
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(provider => new InboxModule<TContext>(
            schema, new InboxMetrics(provider.GetRequiredService<IMeterFactory>(), module)));
        services.AddScoped(provider => new InboxWriter<TContext>(
            provider.GetRequiredService<TContext>(),
            provider.GetRequiredService<InboxModule<TContext>>(),
            provider.GetRequiredService<TimeProvider>()));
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
