using Microsoft.EntityFrameworkCore;

namespace Slotify.Booking.Infrastructure.Persistence;

internal static class BookingDbContextOptions
{
    public static DbContextOptionsBuilder UseBookingNpgsql(this DbContextOptionsBuilder builder, string? connectionString) =>
        builder.UseNpgsql(
            connectionString,
            npgsql => npgsql.MigrationsHistoryTable(BookingDbContext.MigrationsHistoryTable, BookingDbContext.Schema));
}
