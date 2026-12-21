using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OperationResult;
using Slotify.Booking.Application;
using Slotify.Booking.Infrastructure;

namespace Slotify.Booking.Tests;

public class MediatRRegistrationTests
{
    [Fact]
    public async Task Module_registered_like_the_api_resolves_mediator_and_handles_ping()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddBookingModule();
        using var host = builder.Build();
        using var scope = host.Services.CreateScope();

        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var result = await mediator.Send(new Ping("hello"));

        Assert.True(result.IsSuccess);
        Assert.True(result.TryGetValue(out var value));
        Assert.Equal("Pong: hello", value);
    }

    [Fact]
    public void AddBookingApplication_registers_only_booking_handlers()
    {
        var services = new ServiceCollection().AddBookingApplication();

        var handlerImplementations = services
            .Where(descriptor => descriptor.ServiceType.IsGenericType
                && descriptor.ServiceType.GetGenericTypeDefinition() == typeof(IRequestHandler<,>))
            .Select(descriptor => descriptor.ImplementationType)
            .ToList();

        Assert.NotEmpty(handlerImplementations);
        Assert.All(handlerImplementations, type => Assert.Same(typeof(Ping).Assembly, type!.Assembly));
    }

    [Fact]
    public async Task One_add_mediatr_call_per_module_yields_a_single_mediator_with_all_handlers()
    {
        var services = new ServiceCollection();
        services.AddBookingApplication();
        services.AddMediatR(configuration => configuration.RegisterServicesFromAssembly(typeof(OtherModuleRequest).Assembly));
        using var provider = services.BuildServiceProvider();

        var mediator = provider.GetRequiredService<IMediator>();
        var booking = await mediator.Send(new Ping("a"));
        var other = await mediator.Send(new OtherModuleRequest());

        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IMediator));
        Assert.True(booking.IsSuccess);
        Assert.Equal("other", other);
    }

    private sealed record OtherModuleRequest : IRequest<string>;

    private sealed class OtherModuleHandler : IRequestHandler<OtherModuleRequest, string>
    {
        public Task<string> Handle(OtherModuleRequest request, CancellationToken cancellationToken) =>
            Task.FromResult("other");
    }
}
