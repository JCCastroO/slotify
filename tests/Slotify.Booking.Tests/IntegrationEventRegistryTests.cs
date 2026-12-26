using Microsoft.Extensions.DependencyInjection;
using Slotify.BuildingBlocks.Messaging;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore;

namespace Slotify.Booking.Tests;

public class IntegrationEventRegistryTests
{
    [Fact]
    public void A_registered_event_has_its_stable_type_name()
    {
        var registry = new IntegrationEventRegistry();

        registry.Register<OutboxTestEvent>(OutboxTestEvent.TypeName);

        Assert.Equal("booking.test_happened.v1", registry.GetTypeName(typeof(OutboxTestEvent)));
    }

    [Fact]
    public void An_unregistered_event_type_fails()
    {
        var registry = new IntegrationEventRegistry();
        registry.Register<OutboxTestEvent>(OutboxTestEvent.TypeName);

        var exception = Assert.Throws<InvalidOperationException>(() => registry.GetTypeName(typeof(OtherOutboxTestEvent)));

        Assert.Contains(nameof(OtherOutboxTestEvent), exception.Message);
    }

    [Fact]
    public void A_duplicate_type_name_fails()
    {
        var registry = new IntegrationEventRegistry();
        registry.Register<OutboxTestEvent>(OutboxTestEvent.TypeName);

        Assert.Throws<InvalidOperationException>(() => registry.Register<OtherOutboxTestEvent>(OutboxTestEvent.TypeName));
    }

    [Fact]
    public void A_duplicate_event_type_fails()
    {
        var registry = new IntegrationEventRegistry();
        registry.Register<OutboxTestEvent>(OutboxTestEvent.TypeName);

        Assert.Throws<InvalidOperationException>(() => registry.Register<OutboxTestEvent>(OtherOutboxTestEvent.TypeName));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void A_blank_type_name_fails(string typeName)
    {
        Assert.ThrowsAny<ArgumentException>(() => new IntegrationEventRegistry().Register<OutboxTestEvent>(typeName));
    }

    [Fact]
    public void A_type_name_longer_than_the_column_fails()
    {
        var registry = new IntegrationEventRegistry();

        Assert.Throws<ArgumentOutOfRangeException>(() => registry.Register<OutboxTestEvent>(new string('a', 101)));
        registry.Register<OutboxTestEvent>(new string('a', 100));
    }

    [Fact]
    public void Every_registration_goes_to_one_registry_and_a_duplicate_fails_while_services_are_added()
    {
        var services = new ServiceCollection();
        services.AddOutboxWriter();
        services.AddIntegrationEvent<OutboxTestEvent>(OutboxTestEvent.TypeName);
        services.AddOutboxWriter();

        Assert.Throws<InvalidOperationException>(
            () => services.AddIntegrationEvent<OtherOutboxTestEvent>(OutboxTestEvent.TypeName));
        using var provider = services.BuildServiceProvider();
        var registry = Assert.Single(provider.GetServices<IntegrationEventRegistry>());
        Assert.Equal(OutboxTestEvent.TypeName, registry.GetTypeName(typeof(OutboxTestEvent)));
    }
}
