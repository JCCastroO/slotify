using OperationResult;

namespace Slotify.Booking.Application;

public interface IBookingUnitOfWork
{
    Task<Result> SaveChangesAsync(CancellationToken cancellationToken);
}
