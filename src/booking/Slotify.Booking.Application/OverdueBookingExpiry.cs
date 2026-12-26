using Slotify.Booking.Domain;

namespace Slotify.Booking.Application;

public interface IOverdueBookingExpiry
{
    Task<int> RunAsync(DateTimeOffset now, CancellationToken cancellationToken);
}

internal sealed class OverdueBookingExpiry(IReservationRepository reservations, BookingMetrics metrics) : IOverdueBookingExpiry
{
    public async Task<int> RunAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var expired = await reservations.ExpireAllOverduePendingAsync(now, cancellationToken);
        metrics.BookingsExpired(BookingMetrics.JobExpirySource, expired);
        return expired;
    }
}
