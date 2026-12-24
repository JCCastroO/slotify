namespace Slotify.Catalog.Domain;

public interface IDayOffRepository
{
    void Add(DayOff dayOff);

    Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken);
}
