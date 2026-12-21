namespace Slotify.Catalog.Domain;

public static class CatalogErrors
{
    public static CatalogException BusinessNameInvalid { get; } = new(
        "catalog.validation.business_invalid",
        "The business name is not valid.",
        new Dictionary<string, string[]> { ["name"] = [NameMessage] });

    public static CatalogException BusinessTimeZoneInvalid { get; } = new(
        "catalog.validation.business_invalid",
        "The business time zone is not valid.",
        new Dictionary<string, string[]> { ["timeZone"] = [TimeZoneMessage] });

    public static CatalogException BusinessNameTaken { get; } =
        new("catalog.conflict.business_name_taken", "The owner already has a business with this name.");

    public static CatalogException BusinessNotFound { get; } =
        new("catalog.not_found.business", "The business was not found.");

    public static string NameMessage =>
        $"The name must have between 1 and {BusinessName.MaxLength} characters and no control characters.";

    public static string TimeZoneMessage => "The time zone must be a valid IANA id, such as America/Sao_Paulo.";

    public static CatalogException BusinessInvalid(IReadOnlyDictionary<string, string[]> fieldErrors) =>
        new("catalog.validation.business_invalid", "The business is not valid.", fieldErrors);
}
