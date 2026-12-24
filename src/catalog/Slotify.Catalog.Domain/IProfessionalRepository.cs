namespace Slotify.Catalog.Domain;

public interface IProfessionalRepository
{
    void Add(Professional professional);

    Task<Professional?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<Professional?> GetForUpdateAsync(Guid businessId, Guid professionalId, CancellationToken cancellationToken);

    Task<IReadOnlyList<Professional>> ListByBusinessAsync(Guid businessId, bool? isActive, CancellationToken cancellationToken);

    Task<int> CountActiveByBusinessAsync(Guid businessId, CancellationToken cancellationToken);
}
