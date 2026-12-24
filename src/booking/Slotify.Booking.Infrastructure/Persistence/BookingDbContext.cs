using Microsoft.EntityFrameworkCore;
using Slotify.Booking.Domain;

namespace Slotify.Booking.Infrastructure.Persistence;

internal sealed class BookingDbContext(DbContextOptions<BookingDbContext> options) : DbContext(options)
{
    public const string Schema = "booking";

    public const string MigrationsHistoryTable = "__EFMigrationsHistory";

    public DbSet<Reservation> Reservations => Set<Reservation>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(BookingDbContext).Assembly);
    }
}
