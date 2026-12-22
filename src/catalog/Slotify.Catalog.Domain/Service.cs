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

    public static Result<Service> Create(Guid businessId, string? name, int durationMinutes, int priceInCents)
    {
        if (businessId == Guid.Empty)
        {
            throw new ArgumentException("The business id must not be empty.", nameof(businessId));
        }

        var fieldErrors = new Dictionary<string, string[]>();
        if (!ServiceName.Create(name).TryGetValue(out var serviceName))
        {
            fieldErrors["name"] = [CatalogErrors.NameMessage];
        }

        if (!ServiceDuration.Create(durationMinutes).TryGetValue(out var duration))
        {
            fieldErrors["durationMinutes"] = [CatalogErrors.DurationMessage];
        }

        if (!ServicePrice.Create(priceInCents).TryGetValue(out var price))
        {
            fieldErrors["priceInCents"] = [CatalogErrors.PriceMessage];
        }

        return fieldErrors.Count > 0
            ? Result.Error<Service>(CatalogErrors.ServiceInvalid(fieldErrors))
            : Result.Success(new Service(Guid.CreateVersion7(), businessId, serviceName!, duration!, price!));
    }
}
