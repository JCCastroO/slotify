namespace Slotify.Catalog.Contracts;

public interface IBusinessOwnership
{
    Task<bool> IsOwnerOfAsync(Guid businessId, Guid userId, CancellationToken cancellationToken);
}
