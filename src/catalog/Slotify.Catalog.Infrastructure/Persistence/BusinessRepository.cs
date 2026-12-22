using Microsoft.EntityFrameworkCore;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal sealed class BusinessRepository(CatalogDbContext context) : IBusinessRepository
{
    public void Add(Business business) => context.Businesses.Add(business);

    public Task<Business?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        context.Businesses.FirstOrDefaultAsync(business => business.Id == id, cancellationToken);

    public Task<Business?> GetOwnedForUpdateAsync(Guid id, Guid ownerId, CancellationToken cancellationToken) =>
        context.Businesses
            .FromSql($"SELECT * FROM catalog.businesses WHERE id = {id} AND owner_id = {ownerId} FOR UPDATE")
            .AsTracking()
            .FirstOrDefaultAsync(cancellationToken);
}
