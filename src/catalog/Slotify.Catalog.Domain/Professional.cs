using OperationResult;

namespace Slotify.Catalog.Domain;

public sealed class Professional
{
    public const int MaxPerBusiness = 50;

    private Professional() => Name = null!;

    private Professional(Guid id, Guid businessId, ProfessionalName name)
    {
        Id = id;
        BusinessId = businessId;
        Name = name;
    }

    public Guid Id { get; private set; }

    public Guid BusinessId { get; private set; }

    public ProfessionalName Name { get; private set; }

    public static Result<Professional> Register(Guid businessId, string? name)
    {
        if (businessId == Guid.Empty)
        {
            throw new ArgumentException("The business id must not be empty.", nameof(businessId));
        }

        return ProfessionalName.Create(name).TryGetValue(out var professionalName)
            ? Result.Success(new Professional(Guid.CreateVersion7(), businessId, professionalName))
            : Result.Error<Professional>(CatalogErrors.ProfessionalInvalid(
                new Dictionary<string, string[]> { ["name"] = [CatalogErrors.NameMessage] }));
    }

    public override string ToString() => $"{nameof(Professional)} {Id}";
}
