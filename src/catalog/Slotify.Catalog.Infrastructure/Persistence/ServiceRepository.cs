using Microsoft.EntityFrameworkCore;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal sealed class ServiceRepository(CatalogDbContext context) : IServiceRepository
{
    public void Add(Service service) => context.Services.Add(service);

    public Task<Service?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        context.Services.FirstOrDefaultAsync(service => service.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Service>> ListByBusinessAsync(Guid businessId, CancellationToken cancellationToken) =>
        await context.Services
            .Where(service => service.BusinessId == businessId)
            .OrderBy(service => service.Name)
            .ThenBy(service => service.Id)
            .ToListAsync(cancellationToken);

    public Task<int> CountByBusinessAsync(Guid businessId, CancellationToken cancellationToken) =>
        context.Services.CountAsync(service => service.BusinessId == businessId, cancellationToken);
}
