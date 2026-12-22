using OperationResult;

namespace Slotify.Catalog.Domain;

public sealed record ServicePrice
{
    public const int MaxInCents = 10_000_000;
    public const string BrazilianReal = "BRL";

    private ServicePrice(int inCents) => InCents = inCents;

    public int InCents { get; }

    public string Currency => BrazilianReal;

    public static Result<ServicePrice> Create(int inCents) =>
        inCents is >= 0 and <= MaxInCents
            ? Result.Success(new ServicePrice(inCents))
            : Result.Error<ServicePrice>(CatalogErrors.ServiceInvalid(
                new Dictionary<string, string[]> { ["priceInCents"] = [CatalogErrors.PriceMessage] }));
}
