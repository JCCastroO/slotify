namespace Slotify.BuildingBlocks.Messaging;

public sealed class IntegrationEventRegistry
{
    public const int MaxTypeNameLength = 100;

    private readonly Dictionary<Type, string> namesByType = [];

    private readonly Dictionary<string, Type> typesByName = new(StringComparer.Ordinal);

    public void Register<TEvent>(string typeName)
        where TEvent : IIntegrationEvent
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(typeName);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(typeName.Length, MaxTypeNameLength, nameof(typeName));

        if (namesByType.TryGetValue(typeof(TEvent), out var registeredName))
        {
            throw new InvalidOperationException(
                $"Integration event {typeof(TEvent).FullName} is already registered as '{registeredName}'.");
        }

        if (!typesByName.TryAdd(typeName, typeof(TEvent)))
        {
            throw new InvalidOperationException(
                $"Integration event type name '{typeName}' is already registered for {typesByName[typeName].FullName}.");
        }

        namesByType.Add(typeof(TEvent), typeName);
    }

    public string GetTypeName(Type eventType) =>
        namesByType.TryGetValue(eventType, out var typeName)
            ? typeName
            : throw new InvalidOperationException($"Integration event {eventType.FullName} is not registered.");
}
