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
        var result = await transactions.ExecuteAsync(
            ct => ReactivateAsync(request, ct),
            verifySucceeded: null,
            cancellationToken);

        Record(request, result);
        return result.IsSuccess ? Result.Success() : Result.Error(result.Exception!);
    }

    private async Task<Result<ReactivationOutcome>> ReactivateAsync(ReactivateService request, CancellationToken cancellationToken)
    {
        var business = await businesses.GetOwnedForUpdateAsync(request.BusinessId, request.OwnerId, cancellationToken);
        if (business is null)
        {
            return Result.Error<ReactivationOutcome>(CatalogErrors.BusinessNotFound);
        }

        var service = await services.GetByIdAsync(request.ServiceId, cancellationToken);
        if (service is null || service.BusinessId != business.Id)
        {
            return Result.Error<ReactivationOutcome>(CatalogErrors.ServiceNotFound);
        }

        if (service.IsActive)
        {
            return Result.Success(ReactivationOutcome.Unchanged);
        }

        if (await services.CountActiveByBusinessAsync(business.Id, cancellationToken) >= Service.MaxPerBusiness)
        {
            return Result.Error<ReactivationOutcome>(CatalogErrors.ServiceLimitReached);
        }

        service.Reactivate();

        var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        if (!saved.IsSuccess)
        {
            return Result.Error<ReactivationOutcome>(saved.Exception!);
        }

        return Result.Success(ReactivationOutcome.Reactivated);
    }

    private void Record(ReactivateService request, Result<ReactivationOutcome> result)
    {
        if (result.TryGetValue(out var outcome))
        {
            if (outcome == ReactivationOutcome.Unchanged)
            {
                metrics.ServiceStatusChanged(StatusAction.Reactivate, StatusOutcome.Unchanged);
                logger.LogInformation("Service {ServiceId} already active in business {BusinessId}", request.ServiceId, request.BusinessId);
            }
            else
            {
                metrics.ServiceStatusChanged(StatusAction.Reactivate, StatusOutcome.Success);
                logger.LogInformation("Service {ServiceId} reactivated in business {BusinessId}", request.ServiceId, request.BusinessId);
            }

            return;
        }

        var error = result.Exception;
        if (ReferenceEquals(error, CatalogErrors.BusinessNotFound))
        {
            NotFound("business", request.BusinessId);
        }
        else if (ReferenceEquals(error, CatalogErrors.ServiceNotFound))
        {
            NotFound("service", request.ServiceId);
        }
        else if (ReferenceEquals(error, CatalogErrors.ServiceLimitReached))
        {
            metrics.ServiceStatusChanged(StatusAction.Reactivate, StatusOutcome.LimitReached);
            logger.LogInformation("Service {ServiceId} not reactivated in business {BusinessId}: limit reached", request.ServiceId, request.BusinessId);
        }
    }

    private void NotFound(string resource, Guid id)
    {
        metrics.ServiceStatusChanged(StatusAction.Reactivate, StatusOutcome.NotFound);
        logger.LogInformation("Service not reactivated: {Resource} {ResourceId} not found", resource, id);
    }
}
