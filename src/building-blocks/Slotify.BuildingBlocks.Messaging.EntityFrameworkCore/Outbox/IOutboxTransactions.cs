using Microsoft.EntityFrameworkCore;

namespace Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;

public interface IOutboxTransactions
{
    DbContext Context { get; }

    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken);
}
