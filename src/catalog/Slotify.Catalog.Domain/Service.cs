using OperationResult;

namespace Slotify.Catalog.Domain;

public sealed class Service
{
    public const int MaxPerBusiness = 100;

    private Service()
    {
        Name = null!;
        Duration = null!;
        Price = null!;
    }

    private Service(Guid id, Guid businessId, ServiceName name, ServiceDuration duration, ServicePrice price)
    {
        Id = id;
        BusinessId = businessId;
        Name = name;
        Duration = duration;
        Price = price;
    }

    public Guid Id { get; private set; }

    public Guid BusinessId { get; private set; }

    public ServiceName Name { get; private set; }

    public ServiceDuration Duration { get; private set; }

    public ServicePrice Price { get; private set; }

    public bool IsActive { get; private set; } = true;

    public static Result<Service> Create(Guid businessId, string? name, int durationMinutes, int priceInCents)
    {
        if (businessId == Guid.Empty)
        {
            throw new ArgumentException("The business id must not be empty.", nameof(businessId));
        }

        var error = Validate(name, durationMinutes, priceInCents, out var serviceName, out var duration, out var price);
        return error is null
            ? Result.Success(new Service(Guid.CreateVersion7(), businessId, serviceName!, duration!, price!))
            : Result.Error<Service>(error);
    }

    public Result Update(string? name, int durationMinutes, int priceInCents)
    {
        var error = Validate(name, durationMinutes, priceInCents, out var serviceName, out var duration, out var price);
        if (error is not null)
        {
            return Result.Error(error);
        }

        Name = serviceName!;
        Duration = duration!;
        Price = price!;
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

    private static CatalogException? Validate(
        string? name,
        int durationMinutes,
        int priceInCents,
        out ServiceName? serviceName,
        out ServiceDuration? duration,
        out ServicePrice? price)
    {
        var fieldErrors = new Dictionary<string, string[]>();
        if (!ServiceName.Create(name).TryGetValue(out serviceName))
        {
            fieldErrors["name"] = [CatalogErrors.NameMessage];
        }

        if (!ServiceDuration.Create(durationMinutes).TryGetValue(out duration))
        {
            fieldErrors["durationMinutes"] = [CatalogErrors.DurationMessage];
        }

        if (!ServicePrice.Create(priceInCents).TryGetValue(out price))
        {
            fieldErrors["priceInCents"] = [CatalogErrors.PriceMessage];
        }

        return fieldErrors.Count > 0 ? CatalogErrors.ServiceInvalid(fieldErrors) : null;
    }
}
