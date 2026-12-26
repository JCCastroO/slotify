using OperationResult;

namespace Slotify.Payments.Application;

public interface IPaymentsTransactions
{
    Task<Result<T>> ExecuteAsync<T>(
        Func<CancellationToken, Task<Result<T>>> work,
        Func<T, CancellationToken, Task<bool>>? verifySucceeded,
        CancellationToken cancellationToken);
}
