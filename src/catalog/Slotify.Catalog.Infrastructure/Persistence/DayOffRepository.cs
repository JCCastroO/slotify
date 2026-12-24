using Microsoft.EntityFrameworkCore;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal sealed class DayOffRepository(CatalogDbContext context) : IDayOffRepository
{
    public void Add(DayOff dayOff) => context.DaysOff.Add(dayOff);

    public async Task<IReadOnlyList<DayOff>> ListAsync(Guid businessId, Guid professionalId, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        await context.DaysOff
            .AsNoTracking()
            .Where(dayOff => dayOff.BusinessId == businessId
                && dayOff.ProfessionalId == professionalId
                && dayOff.StartDate <= to
                && dayOff.EndDate >= from)
            .OrderBy(dayOff => dayOff.StartDate)
            .ThenBy(dayOff => dayOff.Id)
            .ToListAsync(cancellationToken);

    public async Task<bool> RemoveAsync(Guid businessId, Guid professionalId, Guid id, CancellationToken cancellationToken) =>
        await context.DaysOff
            .Where(dayOff => dayOff.Id == id && dayOff.BusinessId == businessId && dayOff.ProfessionalId == professionalId)
            .ExecuteDeleteAsync(cancellationToken) > 0;

    public Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken) =>
        context.DaysOff.AsNoTracking().AnyAsync(dayOff => dayOff.Id == id, cancellationToken);
}
