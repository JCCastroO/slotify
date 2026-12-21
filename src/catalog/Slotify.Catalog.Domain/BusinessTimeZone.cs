using OperationResult;

namespace Slotify.Catalog.Domain;

public sealed record BusinessTimeZone
{
    public const int MaxLength = 64;

    private BusinessTimeZone(string value) => Value = value;

    public string Value { get; }

    public static Result<BusinessTimeZone> Create(string? input) =>
        IsValid(input)
            ? Result.Success(new BusinessTimeZone(input!))
            : Result.Error<BusinessTimeZone>(CatalogErrors.BusinessTimeZoneInvalid);

    public override string ToString() => Value;

    private static bool IsValid(string? input) =>
        PassesPreCheck(input)
        && TimeZoneInfo.TryFindSystemTimeZoneById(input!, out var zone)
        && zone.HasIanaId
        && string.Equals(zone.Id, input, StringComparison.Ordinal);

    private static bool PassesPreCheck(string? input) =>
        !string.IsNullOrEmpty(input)
        && input.Length <= MaxLength
        && input[0] != '/'
        && !input.Contains("..", StringComparison.Ordinal)
        && input.All(IsAllowedCharacter);

    private static bool IsAllowedCharacter(char c) =>
        c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '+' or '-' or '/';
}
