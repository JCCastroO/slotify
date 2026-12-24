using Slotify.Catalog.Contracts;

namespace Slotify.Catalog.Application;

internal sealed class BusinessOwnership(IBusinessOwnershipReader reader, CatalogMetrics metrics) : IBusinessOwnership
{
    public async Task<bool> IsOwnerOfAsync(Guid businessId, Guid userId, CancellationToken cancellationToken)
    {
        var isOwner = await reader.ExistsOwnedByAsync(businessId, userId, cancellationToken);
        metrics.OwnershipChecked(isOwner);
        return isOwner;
    }
}
