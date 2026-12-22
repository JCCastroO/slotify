using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Slotify.Catalog.Domain;

internal static class CatalogNameRule
{
    public const int MaxLength = 100;

    public static bool TryNormalize(string? input, [NotNullWhen(true)] out string? value)
    {
        value = null;
        var trimmed = input?.Trim();
        if (string.IsNullOrEmpty(trimmed) || !IsWellFormedUtf16(trimmed))
        {
            return false;
        }

        var normalized = trimmed.Normalize(NormalizationForm.FormC);
        if (normalized.Length > MaxLength || normalized.Any(char.IsControl))
        {
            return false;
        }

        value = normalized;
        return true;
    }

    private static bool IsWellFormedUtf16(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(value[i]))
            {
                return false;
            }
        }

        return true;
    }
}
