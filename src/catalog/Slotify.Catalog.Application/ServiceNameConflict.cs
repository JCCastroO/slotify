using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Application;

internal static class ServiceNameConflict
{
    public static async Task<Exception> EnrichAsync(
        IServiceRepository services,
        Guid businessId,
        string? name,
        Exception error,
        CancellationToken cancellationToken)
    {
        if (!ReferenceEquals(error, CatalogErrors.ServiceNameTaken) || !ServiceName.Create(name).TryGetValue(out var serviceName))
        {
            return error;
        }

        var existing = await services.FindByNameAsync(businessId, serviceName, cancellationToken);
        return existing is { IsActive: false } ? CatalogErrors.ServiceNameTakenByInactive(existing.Id) : error;
    }
}
