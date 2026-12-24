using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal static class ExclusionViolationErrors
{
    private static readonly Dictionary<string, CatalogException> ByConstraint = new(StringComparer.Ordinal)
    {
        [DayOffConfiguration.NoOverlapConstraint] = CatalogErrors.DayOffOverlap,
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
