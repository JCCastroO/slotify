using Microsoft.Extensions.Hosting;
using Slotify.Booking.Application;

namespace Slotify.Booking.Infrastructure;

public static class BookingModule
{
    public static IHostApplicationBuilder AddBookingModule(this IHostApplicationBuilder builder)
    {
        builder.Services.AddBookingApplication();
        return builder;
    }
}
