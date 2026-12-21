namespace Slotify.Catalog.Domain;

public interface IBusinessRepository
{
    void Add(Business business);

    Task<Business?> GetByIdAsync(Guid id, CancellationToken cancellationToken);
}
