using OperationResult;

namespace Slotify.Payments.Application;

public interface IPaymentsUnitOfWork
{
    Task<Result> SaveChangesAsync(CancellationToken cancellationToken);
}
