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
        var value = input?.Trim().Normalize(NormalizationForm.FormC);
        if (string.IsNullOrEmpty(value) || value.Length > MaxLength || value.Any(char.IsControl))
        {
            return Result.Error<BusinessName>(CatalogErrors.BusinessNameInvalid);
        }

        return Result.Success(new BusinessName(value));
    }

    public override string ToString() => Value;
}
