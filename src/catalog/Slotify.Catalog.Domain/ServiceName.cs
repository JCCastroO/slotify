using OperationResult;

namespace Slotify.Catalog.Domain;

public sealed record ServiceName
{
    public const int MaxLength = CatalogNameRule.MaxLength;

    private ServiceName(string value) => Value = value;

    public string Value { get; }

    public static Result<ServiceName> Create(string? input) =>
        CatalogNameRule.TryNormalize(input, out var value)
            ? Result.Success(new ServiceName(value))
            : Result.Error<ServiceName>(CatalogErrors.ServiceInvalid(
                new Dictionary<string, string[]> { ["name"] = [CatalogErrors.NameMessage] }));

    public override string ToString() => Value;
}
