using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Slotify.Booking.Application;
using Slotify.Booking.Domain;
using Slotify.Booking.Infrastructure.Persistence;

namespace Slotify.Booking.Infrastructure;

public static class BookingModule
{
    public const string ConnectionName = "slotify";

    public static IHostApplicationBuilder AddBookingModule(this IHostApplicationBuilder builder)
    {
        builder.Services.AddBookingApplication();

        builder.Services.AddDbContext<BookingDbContext>((services, options) =>
            options.UseBookingNpgsql(
                services.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionName),
                services.GetRequiredService<IBookingDeadlockRetryRecorder>()));
        builder.EnrichNpgsqlDbContext<BookingDbContext>(settings => settings.DisableRetry = true);

        builder.Services.AddScoped<IReservationRepository, ReservationRepository>();
        builder.Services.AddScoped<IIdempotencyKeys, IdempotencyKeys>();
        builder.Services.AddScoped<IBookingUnitOfWork>(services => services.GetRequiredService<BookingDbContext>());
        builder.Services.AddScoped<IBookingTransactions>(services => services.GetRequiredService<BookingDbContext>());

        return builder;
    }

    public static async Task MigrateBookingModuleAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
        await context.Database.MigrateAsync(cancellationToken);
    }
}
