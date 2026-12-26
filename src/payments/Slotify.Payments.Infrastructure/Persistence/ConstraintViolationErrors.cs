using Slotify.Payments.Domain;

namespace Slotify.Payments.Infrastructure.Persistence;

internal static class ConstraintViolationErrors
{
    private static readonly Dictionary<string, PaymentsException> ByConstraint = new(StringComparer.Ordinal)
    {
        [ChargeConfiguration.BookingIdIndex] = PaymentsErrors.ChargeAlreadyExists,
    };

    public static bool TryGet(string? constraintName, out PaymentsException error)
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
