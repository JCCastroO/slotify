using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal static class UniqueViolationErrors
{
    private static readonly Dictionary<string, CatalogException> ByConstraint = new(StringComparer.Ordinal)
    {
        [BusinessConfiguration.UniqueOwnerNameIndex] = CatalogErrors.BusinessNameTaken,
        [ServiceConfiguration.UniqueBusinessNameIndex] = CatalogErrors.ServiceNameTaken,
        [ProfessionalServiceConfiguration.PrimaryKey] = CatalogErrors.ServiceAlreadyAssigned,
    };

    public static bool TryGet(string? constraintName, out CatalogException error)
    {
        if (constraintName is not null && ByConstraint.TryGetValue(constraintName, out var found))
        {
            error = found;
            return true;
        }

        error = null!;
        return false;
    }
}
