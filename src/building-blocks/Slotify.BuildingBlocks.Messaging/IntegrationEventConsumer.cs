namespace Slotify.BuildingBlocks.Messaging;

public sealed class IntegrationEventConsumer
{
    public const int MaxNameLength = 100;

    private IntegrationEventConsumer(
        string name,
        Type eventType,
        Func<IServiceProvider, IIntegrationEvent, CancellationToken, Task> handle)
    {
        Name = name;
        EventType = eventType;
        HandleAsync = handle;
    }

    public string Name { get; }

    public Type EventType { get; }

    public Func<IServiceProvider, IIntegrationEvent, CancellationToken, Task> HandleAsync { get; }

    public static IntegrationEventConsumer For<TEvent, THandler>(string name)
        where TEvent : IIntegrationEvent
        where THandler : class, IIntegrationEventHandler<TEvent>
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(name.Length, MaxNameLength, nameof(name));

        return new IntegrationEventConsumer(
            name,
            typeof(TEvent),
            (services, message, cancellationToken) =>
            {
                var handler = services.GetService(typeof(THandler)) as THandler
                    ?? throw new InvalidOperationException($"Handler {typeof(THandler).FullName} is not registered.");
                return handler.HandleAsync((TEvent)message, cancellationToken);
            });
    }
}
