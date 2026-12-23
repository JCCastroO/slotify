using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Application;

public sealed record ServiceDetails(Guid Id, Guid BusinessId, string Name, int DurationMinutes, int PriceInCents, string Currency, bool IsActive);

public sealed record ListServices(Guid OwnerId, Guid BusinessId, bool? IsActive = null) : IRequest<Result<IReadOnlyList<ServiceDetails>>>;

public sealed record GetService(Guid OwnerId, Guid BusinessId, Guid ServiceId) : IRequest<Result<ServiceDetails>>;

internal sealed class ListServicesHandler(
    IBusinessRepository businesses,
    IServiceRepository services,
    CatalogMetrics metrics,
    ILogger<ListServicesHandler> logger) : IRequestHandler<ListServices, Result<IReadOnlyList<ServiceDetails>>>
{
    public async Task<Result<IReadOnlyList<ServiceDetails>>> Handle(ListServices request, CancellationToken cancellationToken)
    {
        var business = await businesses.GetByIdAsync(request.BusinessId, cancellationToken);
        if (business is null || business.OwnerId != request.OwnerId)
        {
            metrics.ServiceListed(ReadOutcome.NotFound);
            logger.LogInformation("Services not listed: business {BusinessId} not found for owner {OwnerId}", request.BusinessId, request.OwnerId);
            return Result.Error<IReadOnlyList<ServiceDetails>>(CatalogErrors.BusinessNotFound);
        }

        var items = await services.ListByBusinessAsync(business.Id, request.IsActive, cancellationToken);
        metrics.ServiceListed(ReadOutcome.Found);
        logger.LogInformation("Listed {Count} services of business {BusinessId}", items.Count, business.Id);
        return Result.Success<IReadOnlyList<ServiceDetails>>(items.Select(ServiceMapping.ToDetails).ToList());
    }
}

internal sealed class GetServiceHandler(
    IBusinessRepository businesses,
    IServiceRepository services,
    CatalogMetrics metrics,
    ILogger<GetServiceHandler> logger) : IRequestHandler<GetService, Result<ServiceDetails>>
{
    public async Task<Result<ServiceDetails>> Handle(GetService request, CancellationToken cancellationToken)
    {
        var business = await businesses.GetByIdAsync(request.BusinessId, cancellationToken);
        if (business is null || business.OwnerId != request.OwnerId)
        {
            metrics.ServiceRead(ReadOutcome.NotFound);
            logger.LogInformation("Service not read: business {BusinessId} not found for owner {OwnerId}", request.BusinessId, request.OwnerId);
            return Result.Error<ServiceDetails>(CatalogErrors.BusinessNotFound);
        }

        var service = await services.GetByIdAsync(request.ServiceId, cancellationToken);
        if (service is null || service.BusinessId != business.Id)
        {
            metrics.ServiceRead(ReadOutcome.NotFound);
            logger.LogInformation("Service {ServiceId} not found in business {BusinessId}", request.ServiceId, business.Id);
            return Result.Error<ServiceDetails>(CatalogErrors.ServiceNotFound);
        }

        metrics.ServiceRead(ReadOutcome.Found);
        logger.LogInformation("Service {ServiceId} read from business {BusinessId}", service.Id, business.Id);
        return Result.Success(ServiceMapping.ToDetails(service));
    }
}

internal static class ServiceMapping
{
    public static ServiceDetails ToDetails(Service service) => new(
        service.Id,
        service.BusinessId,
        service.Name.Value,
        service.Duration.Minutes,
        service.Price.InCents,
        service.Price.Currency,
        service.IsActive);
}
