namespace Slotify.Catalog.Application;

public interface ICatalogTransactions
{
    Task<ICatalogTransaction> BeginAsync(CancellationToken cancellationToken);
}

public interface ICatalogTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken);
}
