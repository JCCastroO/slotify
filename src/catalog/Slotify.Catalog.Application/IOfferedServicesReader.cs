namespace Slotify.Catalog.Application;

public interface IOfferedServicesReader
{
    Task<OfferedServices?> ReadAsync(Guid businessId, CancellationToken cancellationToken);
}
