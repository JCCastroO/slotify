using OperationResult;

namespace Slotify.Catalog.Application;

public interface ICatalogUnitOfWork
{
    Task<Result> SaveChangesAsync(CancellationToken cancellationToken);
}
