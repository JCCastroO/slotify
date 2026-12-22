using OperationResult;

namespace Slotify.Catalog.Domain;

public sealed record ProfessionalName
{
    public const int MaxLength = CatalogNameRule.MaxLength;

    private ProfessionalName(string value) => Value = value;

    public string Value { get; }

    public static Result<ProfessionalName> Create(string? input) =>
        CatalogNameRule.TryNormalize(input, out var value)
            ? Result.Success(new ProfessionalName(value))
            : Result.Error<ProfessionalName>(CatalogErrors.ProfessionalInvalid(
                new Dictionary<string, string[]> { ["name"] = [CatalogErrors.NameMessage] }));

    public override string ToString() => nameof(ProfessionalName);
}
