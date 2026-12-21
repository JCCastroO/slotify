using System.Text;
using OperationResult;

namespace Slotify.Catalog.Domain;

public sealed record BusinessName
{
    public const int MaxLength = 100;

    private BusinessName(string value) => Value = value;

    public string Value { get; }

    public static Result<BusinessName> Create(string? input)
    {
        var trimmed = input?.Trim();
        if (string.IsNullOrEmpty(trimmed) || !IsWellFormedUtf16(trimmed))
        {
            return Result.Error<BusinessName>(CatalogErrors.BusinessNameInvalid);
        }

        var value = trimmed.Normalize(NormalizationForm.FormC);
        if (value.Length > MaxLength || value.Any(char.IsControl))
        {
            return Result.Error<BusinessName>(CatalogErrors.BusinessNameInvalid);
        }

        return Result.Success(new BusinessName(value));
    }

    public override string ToString() => Value;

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
