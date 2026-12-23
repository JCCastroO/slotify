using OperationResult;

namespace Slotify.Identity.Application;

public interface IIdentityTransactions
{
    Task<Result<T>> ExecuteAsync<T>(
        Func<CancellationToken, Task<Result<T>>> work,
        Func<T, CancellationToken, Task<bool>>? verifySucceeded,
        CancellationToken cancellationToken);
}
