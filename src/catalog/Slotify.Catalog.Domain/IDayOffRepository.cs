namespace Slotify.Catalog.Domain;

public interface IDayOffRepository
{
    void Add(DayOff dayOff);

    Task<IReadOnlyList<DayOff>> ListAsync(Guid businessId, Guid professionalId, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    Task<bool> RemoveAsync(Guid businessId, Guid professionalId, Guid id, CancellationToken cancellationToken);

    Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken);
}
