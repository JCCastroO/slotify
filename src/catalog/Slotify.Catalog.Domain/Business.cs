using OperationResult;

namespace Slotify.Catalog.Domain;

public sealed class Business
{
    private Business()
    {
        Name = null!;
        TimeZone = null!;
    }

    private Business(Guid id, Guid ownerId, BusinessName name, BusinessTimeZone timeZone)
    {
        Id = id;
        OwnerId = ownerId;
        Name = name;
        TimeZone = timeZone;
    }

    public Guid Id { get; private set; }

    public Guid OwnerId { get; private set; }

    public BusinessName Name { get; private set; }

    public BusinessTimeZone TimeZone { get; private set; }

    public static Result<Business> Register(Guid ownerId, string? name, string? timeZone)
    {
        if (ownerId == Guid.Empty)
        {
            throw new ArgumentException("The owner id must not be empty.", nameof(ownerId));
        }

        var fieldErrors = new Dictionary<string, string[]>();
        var validName = BusinessName.Create(name);
        if (!validName.TryGetValue(out var businessName))
        {
            fieldErrors["name"] = [CatalogErrors.NameMessage];
        }

        var validTimeZone = BusinessTimeZone.Create(timeZone);
        if (!validTimeZone.TryGetValue(out var businessTimeZone))
        {
            fieldErrors["timeZone"] = [CatalogErrors.TimeZoneMessage];
        }

        return fieldErrors.Count > 0
            ? Result.Error<Business>(CatalogErrors.BusinessInvalid(fieldErrors))
            : Result.Success(new Business(Guid.CreateVersion7(), ownerId, businessName!, businessTimeZone!));
    }
}
