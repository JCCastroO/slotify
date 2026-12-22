namespace Slotify.Catalog.Domain;

public interface IBusinessRepository
{
    void Add(Business business);

    Task<Business?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<Business?> GetOwnedForUpdateAsync(Guid id, Guid ownerId, CancellationToken cancellationToken);
}
