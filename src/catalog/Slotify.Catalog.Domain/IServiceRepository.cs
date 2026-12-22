namespace Slotify.Catalog.Domain;

public interface IServiceRepository
{
    void Add(Service service);

    Task<Service?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<IReadOnlyList<Service>> ListByBusinessAsync(Guid businessId, CancellationToken cancellationToken);

    Task<int> CountByBusinessAsync(Guid businessId, CancellationToken cancellationToken);
}
