namespace Slotify.Catalog.Application;

public interface IBusinessOwnershipReader
{
    Task<bool> ExistsOwnedByAsync(Guid businessId, Guid ownerId, CancellationToken cancellationToken);
}
