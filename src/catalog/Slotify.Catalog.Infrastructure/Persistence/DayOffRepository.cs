using Microsoft.EntityFrameworkCore;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal sealed class DayOffRepository(CatalogDbContext context) : IDayOffRepository
{
    public void Add(DayOff dayOff) => context.DaysOff.Add(dayOff);

    public Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken) =>
        context.DaysOff.AsNoTracking().AnyAsync(dayOff => dayOff.Id == id, cancellationToken);
}
