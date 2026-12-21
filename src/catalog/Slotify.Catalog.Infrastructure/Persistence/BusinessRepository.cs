using Microsoft.EntityFrameworkCore;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal sealed class BusinessRepository(CatalogDbContext context) : IBusinessRepository
{
    public void Add(Business business) => context.Businesses.Add(business);

    public Task<Business?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        context.Businesses.FirstOrDefaultAsync(business => business.Id == id, cancellationToken);
}
