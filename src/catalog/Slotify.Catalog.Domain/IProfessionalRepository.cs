namespace Slotify.Catalog.Domain;

public interface IProfessionalRepository
{
    void Add(Professional professional);

    Task<Professional?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<IReadOnlyList<Professional>> ListByBusinessAsync(Guid businessId, CancellationToken cancellationToken);

    Task<int> CountActiveByBusinessAsync(Guid businessId, CancellationToken cancellationToken);
}
