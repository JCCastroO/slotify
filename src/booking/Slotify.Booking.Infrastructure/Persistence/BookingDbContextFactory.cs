using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Slotify.Booking.Infrastructure.Persistence;

internal sealed class BookingDbContextFactory : IDesignTimeDbContextFactory<BookingDbContext>
{
    private const string DesignTimeConnectionString =
        "Host=localhost;Database=slotify;Username=postgres;Password=design-time-only";

    public BookingDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<BookingDbContext>();
        builder.UseBookingNpgsql(DesignTimeConnectionString);

        return new BookingDbContext(builder.Options);
    }
}
