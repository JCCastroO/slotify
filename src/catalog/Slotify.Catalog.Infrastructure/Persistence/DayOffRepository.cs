using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal sealed class DayOffRepository(CatalogDbContext context) : IDayOffRepository
{
    public void Add(DayOff dayOff) => context.DaysOff.Add(dayOff);
}
