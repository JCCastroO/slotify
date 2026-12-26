using Microsoft.EntityFrameworkCore;
using OperationResult;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;
using Slotify.Payments.Application;

namespace Slotify.Payments.Infrastructure.Persistence;

internal sealed class PaymentsOutboxTransactions(PaymentsDbContext context, IPaymentsTransactions transactions) : IOutboxTransactions
{
    public DbContext Context => context;

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        var result = await transactions.ExecuteAsync(
            async ct => Result.Success(await work(ct)),
            verifySucceeded: null,
            cancellationToken);
        return result.TryGetValue(out var value)
            ? value
            : throw new InvalidOperationException("The outbox transaction was rolled back.");
    }
}
