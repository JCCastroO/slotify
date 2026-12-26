using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore;
using Slotify.Booking.Application;
using Slotify.Booking.Domain;
using Slotify.Booking.Infrastructure.Persistence;
using Slotify.ServiceDefaults.Cleanup;

namespace Slotify.Booking.Infrastructure;

public static class BookingModule
{
    public const string ConnectionName = "slotify";

    public static IHostApplicationBuilder AddBookingModule(this IHostApplicationBuilder builder)
    {
        builder.Services.AddOptions<IdempotencyKeyCleanupOptions>()
            .BindConfiguration(IdempotencyKeyCleanupOptions.SectionName)
            .Validate(options => options.IsValid, "Booking idempotency key cleanup needs a positive Retention and BatchSize.")
            .ValidateOnStart();
        builder.Services.AddSingleton(services => services.GetRequiredService<IOptions<IdempotencyKeyCleanupOptions>>().Value);
        builder.Services.AddOptions<ExpireOverdueBookingsOptions>()
            .BindConfiguration(ExpireOverdueBookingsOptions.SectionName)
            .Validate(options => options.IsValid, "Booking:ExpiryJob:Interval must be between 1 second and 1 day.")
            .ValidateOnStart();
        builder.Services.AddBookingApplication();
        builder.Services.AddHostedService<ExpireOverdueBookingsService>();
        builder.Services.AddCleanupTask<IdempotencyKeyCleanupTask>();

        builder.Services.AddDbContext<BookingDbContext>((services, options) =>
            options.UseBookingNpgsql(
                services.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionName),
                services.GetRequiredService<IBookingDeadlockRetryRecorder>()));
        builder.EnrichNpgsqlDbContext<BookingDbContext>(settings => settings.DisableRetry = true);

        builder.Services.AddScoped<IReservationRepository, ReservationRepository>();
        builder.Services.AddScoped<IIdempotencyKeys, IdempotencyKeys>();
        builder.Services.AddScoped<IBookingUnitOfWork>(services => services.GetRequiredService<BookingDbContext>());
        builder.Services.AddScoped<IBookingTransactions>(services => services.GetRequiredService<BookingDbContext>());
        builder.Services.AddOutboxWriter();
        builder.Services.AddScoped<IBookingOutbox, BookingOutbox>();
        builder.Services.AddOutboxDispatcher<BookingOutboxTransactions>("Booking", BookingDbContext.Schema);
        builder.Services.AddInbox<BookingDbContext>("Booking", BookingDbContext.Schema);
        builder.Services.AddScoped<IBookingInbox, BookingInbox>();

        return builder;
    }

    public static async Task MigrateBookingModuleAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
        await context.Database.MigrateAsync(cancellationToken);
    }
}
