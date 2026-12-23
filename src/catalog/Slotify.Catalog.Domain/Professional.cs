using OperationResult;

namespace Slotify.Catalog.Domain;

public sealed class Professional
{
    public const int MaxPerBusiness = 50;

    private readonly List<ProfessionalService> _services = [];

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

    public bool IsActive { get; private set; } = true;

    public IReadOnlyCollection<Guid> ServiceIds => _services.Select(link => link.ServiceId).ToArray();

    public static Result<Professional> Register(Guid businessId, string? name)
    {
        if (businessId == Guid.Empty)
        {
            throw new ArgumentException("The business id must not be empty.", nameof(businessId));
        }

        return ProfessionalName.Create(name).TryGetValue(out var professionalName)
            ? Result.Success(new Professional(Guid.CreateVersion7(), businessId, professionalName))
            : Result.Error<Professional>(InvalidName());
    }

    public Result Rename(string? name)
    {
        if (!ProfessionalName.Create(name).TryGetValue(out var professionalName))
        {
            return Result.Error(InvalidName());
        }

        Name = professionalName;
        return Result.Success();
    }

    public bool Deactivate()
    {
        var changed = IsActive;
        IsActive = false;
        return changed;
    }

    public bool Reactivate()
    {
        var changed = !IsActive;
        IsActive = true;
        return changed;
    }

    public Result AssignService(Service service)
    {
        ArgumentNullException.ThrowIfNull(service);

        if (service.BusinessId != BusinessId)
        {
            return Result.Error(CatalogErrors.ServiceNotFound);
        }

        if (_services.Exists(link => link.ServiceId == service.Id))
        {
            return Result.Success();
        }

        if (!service.IsActive)
        {
            return Result.Error(CatalogErrors.ServiceInactive);
        }

        if (!IsActive)
        {
            return Result.Error(CatalogErrors.ProfessionalInactive);
        }

        _services.Add(new ProfessionalService(BusinessId, Id, service.Id));
        return Result.Success();
    }

    public bool UnassignService(Guid serviceId) => _services.RemoveAll(link => link.ServiceId == serviceId) > 0;

    public override string ToString() => $"{nameof(Professional)} {Id}";

    private static CatalogException InvalidName() =>
        CatalogErrors.ProfessionalInvalid(new Dictionary<string, string[]> { ["name"] = [CatalogErrors.NameMessage] });
}
