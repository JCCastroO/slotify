using OperationResult;

namespace Slotify.Catalog.Application;

public interface ICatalogTransactions
{
    Task<Result<T>> ExecuteAsync<T>(
        Func<CancellationToken, Task<Result<T>>> work,
        Func<T, CancellationToken, Task<bool>>? verifySucceeded,
        CancellationToken cancellationToken);
}
