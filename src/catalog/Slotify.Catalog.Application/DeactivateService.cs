using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Application;

public sealed record DeactivateService(Guid OwnerId, Guid BusinessId, Guid ServiceId) : IRequest<Result>;

internal sealed class DeactivateServiceHandler(
    IBusinessRepository businesses,
    IServiceRepository services,
    ICatalogUnitOfWork unitOfWork,
    CatalogMetrics metrics,
    ILogger<DeactivateServiceHandler> logger) : IRequestHandler<DeactivateService, Result>
{
    public async Task<Result> Handle(DeactivateService request, CancellationToken cancellationToken)
    {
        var business = await businesses.GetByIdAsync(request.BusinessId, cancellationToken);
        if (business is null || business.OwnerId != request.OwnerId)
        {
            return NotFound(CatalogErrors.BusinessNotFound, "business", request.BusinessId);
        }

        var service = await services.GetByIdAsync(request.ServiceId, cancellationToken);
        if (service is null || service.BusinessId != business.Id)
        {
            return NotFound(CatalogErrors.ServiceNotFound, "service", request.ServiceId);
        }

        if (!service.Deactivate())
        {
            metrics.ServiceStatusChanged(StatusAction.Deactivate, StatusOutcome.Unchanged);
            logger.LogInformation("Service {ServiceId} already inactive in business {BusinessId}", service.Id, business.Id);
            return Result.Success();
        }

        var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        if (!saved.IsSuccess)
        {
            return saved;
        }

        metrics.ServiceStatusChanged(StatusAction.Deactivate, StatusOutcome.Success);
        logger.LogInformation("Service {ServiceId} deactivated in business {BusinessId}", service.Id, business.Id);
        return Result.Success();
    }

    private Result NotFound(Exception error, string resource, Guid id)
    {
        metrics.ServiceStatusChanged(StatusAction.Deactivate, StatusOutcome.NotFound);
        logger.LogInformation("Service not deactivated: {Resource} {ResourceId} not found", resource, id);
        return Result.Error(error);
    }
}
