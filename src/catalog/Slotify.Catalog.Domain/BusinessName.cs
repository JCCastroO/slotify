using OperationResult;

namespace Slotify.Catalog.Domain;

public sealed record BusinessName
{
    public const int MaxLength = CatalogNameRule.MaxLength;

    private BusinessName(string value) => Value = value;

    public string Value { get; }

    public static Result<BusinessName> Create(string? input) =>
        CatalogNameRule.TryNormalize(input, out var value)
            ? Result.Success(new BusinessName(value))
            : Result.Error<BusinessName>(CatalogErrors.BusinessNameInvalid);

    public override string ToString() => Value;
}
