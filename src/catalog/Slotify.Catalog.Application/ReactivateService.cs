using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Application;

public sealed record ReactivateService(Guid OwnerId, Guid BusinessId, Guid ServiceId) : IRequest<Result>;

internal sealed class ReactivateServiceHandler(
    IBusinessRepository businesses,
    IServiceRepository services,
    ICatalogUnitOfWork unitOfWork,
    ICatalogTransactions transactions,
    CatalogMetrics metrics,
    ILogger<ReactivateServiceHandler> logger) : IRequestHandler<ReactivateService, Result>
{
    public async Task<Result> Handle(ReactivateService request, CancellationToken cancellationToken)
    {
        await using var transaction = await transactions.BeginAsync(cancellationToken);

        var business = await businesses.GetOwnedForUpdateAsync(request.BusinessId, request.OwnerId, cancellationToken);
        if (business is null)
        {
            return NotFound(CatalogErrors.BusinessNotFound, "business", request.BusinessId);
        }

        var service = await services.GetByIdAsync(request.ServiceId, cancellationToken);
        if (service is null || service.BusinessId != business.Id)
        {
            return NotFound(CatalogErrors.ServiceNotFound, "service", request.ServiceId);
        }

        if (service.IsActive)
        {
            metrics.ServiceStatusChanged(StatusAction.Reactivate, StatusOutcome.Unchanged);
            logger.LogInformation("Service {ServiceId} already active in business {BusinessId}", service.Id, business.Id);
            return Result.Success();
        }

        if (await services.CountActiveByBusinessAsync(business.Id, cancellationToken) >= Service.MaxPerBusiness)
        {
            metrics.ServiceStatusChanged(StatusAction.Reactivate, StatusOutcome.LimitReached);
            logger.LogInformation("Service {ServiceId} not reactivated in business {BusinessId}: limit reached", service.Id, business.Id);
            return Result.Error(CatalogErrors.ServiceLimitReached);
        }

        service.Reactivate();

        var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        if (!saved.IsSuccess)
        {
            return saved;
        }

        await transaction.CommitAsync(cancellationToken);

        metrics.ServiceStatusChanged(StatusAction.Reactivate, StatusOutcome.Success);
        logger.LogInformation("Service {ServiceId} reactivated in business {BusinessId}", service.Id, business.Id);
        return Result.Success();
    }

    private Result NotFound(Exception error, string resource, Guid id)
    {
        metrics.ServiceStatusChanged(StatusAction.Reactivate, StatusOutcome.NotFound);
        logger.LogInformation("Service not reactivated: {Resource} {ResourceId} not found", resource, id);
        return Result.Error(error);
    }
}
