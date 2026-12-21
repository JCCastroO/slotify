using OperationResult;

namespace Slotify.Identity.Application;

public interface IIdentityUnitOfWork
{
    Task<Result> SaveChangesAsync(CancellationToken cancellationToken);
}
