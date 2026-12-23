using Microsoft.EntityFrameworkCore;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal sealed class ServiceRepository(CatalogDbContext context) : IServiceRepository
{
    public void Add(Service service) => context.Services.Add(service);

    public Task<Service?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        context.Services.FirstOrDefaultAsync(service => service.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Service>> ListByBusinessAsync(Guid businessId, bool? isActive, CancellationToken cancellationToken) =>
        await context.Services
            .Where(service => service.BusinessId == businessId && (isActive == null || service.IsActive == isActive))
            .OrderBy(service => service.Name)
            .ThenBy(service => service.Id)
            .ToListAsync(cancellationToken);

    public Task<int> CountActiveByBusinessAsync(Guid businessId, CancellationToken cancellationToken) =>
        context.Services.CountAsync(service => service.BusinessId == businessId && service.IsActive, cancellationToken);

    public Task<Service?> FindByNameAsync(Guid businessId, ServiceName name, CancellationToken cancellationToken) =>
        context.Services.FirstOrDefaultAsync(
            service => service.BusinessId == businessId && service.Name == name,
            cancellationToken);
}
