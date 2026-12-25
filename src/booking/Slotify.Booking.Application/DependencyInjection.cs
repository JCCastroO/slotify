using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Slotify.Booking.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddBookingApplication(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(new IdempotencyKeyCleanupOptions());
        services.AddSingleton<BookingMetrics>();
        services.AddScoped<IIdempotencyKeyCleanup, IdempotencyKeyCleanup>();
        services.AddSingleton<IBookingDeadlockRetryRecorder>(provider => provider.GetRequiredService<BookingMetrics>());
        return services.AddMediatR(configuration =>
            configuration.RegisterServicesFromAssembly(typeof(AssemblyReference).Assembly));
    }
}
