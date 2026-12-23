namespace Slotify.Catalog.Domain;

public interface IServiceRepository
{
    void Add(Service service);

    Task<Service?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<IReadOnlyList<Service>> ListByBusinessAsync(Guid businessId, bool? isActive, CancellationToken cancellationToken);

    Task<int> CountActiveByBusinessAsync(Guid businessId, CancellationToken cancellationToken);

    Task<Service?> FindByNameAsync(Guid businessId, ServiceName name, CancellationToken cancellationToken);
}
