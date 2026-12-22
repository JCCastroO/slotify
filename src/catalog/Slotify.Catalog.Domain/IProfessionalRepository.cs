namespace Slotify.Catalog.Domain;

public interface IProfessionalRepository
{
    void Add(Professional professional);

    Task<Professional?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<IReadOnlyList<Professional>> ListByBusinessAsync(Guid businessId, CancellationToken cancellationToken);

    Task<int> CountByBusinessAsync(Guid businessId, CancellationToken cancellationToken);
}
