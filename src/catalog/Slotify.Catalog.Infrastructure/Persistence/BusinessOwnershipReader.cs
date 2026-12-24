using Microsoft.EntityFrameworkCore;
using Slotify.Catalog.Application;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal sealed class BusinessOwnershipReader(CatalogDbContext context) : IBusinessOwnershipReader
{
    public Task<bool> ExistsOwnedByAsync(Guid businessId, Guid ownerId, CancellationToken cancellationToken) =>
        context.Businesses.AsNoTracking().AnyAsync(business => business.Id == businessId && business.OwnerId == ownerId, cancellationToken);
}
