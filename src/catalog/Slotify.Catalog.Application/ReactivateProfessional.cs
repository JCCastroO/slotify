using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Application;

public sealed record ReactivateProfessional(Guid OwnerId, Guid BusinessId, Guid ProfessionalId) : IRequest<Result>;

internal sealed class ReactivateProfessionalHandler(
    IBusinessRepository businesses,
    IProfessionalRepository professionals,
    ICatalogUnitOfWork unitOfWork,
    ICatalogTransactions transactions,
    CatalogMetrics metrics,
    ILogger<ReactivateProfessionalHandler> logger) : IRequestHandler<ReactivateProfessional, Result>
{
    public async Task<Result> Handle(ReactivateProfessional request, CancellationToken cancellationToken)
    {
        var result = await transactions.ExecuteAsync(
            ct => ReactivateAsync(request, ct),
            verifySucceeded: null,
            cancellationToken);

        Record(request, result);
        return result.IsSuccess ? Result.Success() : Result.Error(result.Exception!);
    }

    private async Task<Result<ReactivationOutcome>> ReactivateAsync(ReactivateProfessional request, CancellationToken cancellationToken)
    {
        var business = await businesses.GetOwnedForUpdateAsync(request.BusinessId, request.OwnerId, cancellationToken);
        if (business is null)
        {
            return Result.Error<ReactivationOutcome>(CatalogErrors.BusinessNotFound);
        }

        var professional = await professionals.GetByIdAsync(request.ProfessionalId, cancellationToken);
        if (professional is null || professional.BusinessId != business.Id)
        {
            return Result.Error<ReactivationOutcome>(CatalogErrors.ProfessionalNotFound);
        }

        if (professional.IsActive)
        {
            return Result.Success(ReactivationOutcome.Unchanged);
        }

        if (await professionals.CountActiveByBusinessAsync(business.Id, cancellationToken) >= Professional.MaxPerBusiness)
        {
            return Result.Error<ReactivationOutcome>(CatalogErrors.ProfessionalLimitReached);
        }

        professional.Reactivate();

        var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        if (!saved.IsSuccess)
        {
            return Result.Error<ReactivationOutcome>(saved.Exception!);
        }

        return Result.Success(ReactivationOutcome.Reactivated);
    }

    private void Record(ReactivateProfessional request, Result<ReactivationOutcome> result)
    {
        if (result.TryGetValue(out var outcome))
        {
            if (outcome == ReactivationOutcome.Unchanged)
            {
                metrics.ProfessionalStatusChanged(StatusAction.Reactivate, StatusOutcome.Unchanged);
                logger.LogInformation("Professional {ProfessionalId} already active in business {BusinessId}", request.ProfessionalId, request.BusinessId);
            }
            else
            {
                metrics.ProfessionalStatusChanged(StatusAction.Reactivate, StatusOutcome.Success);
                logger.LogInformation("Professional {ProfessionalId} reactivated in business {BusinessId}", request.ProfessionalId, request.BusinessId);
            }

            return;
        }

        var error = result.Exception;
        if (ReferenceEquals(error, CatalogErrors.BusinessNotFound))
        {
            NotFound("business", request.BusinessId);
        }
        else if (ReferenceEquals(error, CatalogErrors.ProfessionalNotFound))
        {
            NotFound("professional", request.ProfessionalId);
        }
        else if (ReferenceEquals(error, CatalogErrors.ProfessionalLimitReached))
        {
            metrics.ProfessionalStatusChanged(StatusAction.Reactivate, StatusOutcome.LimitReached);
            logger.LogInformation("Professional {ProfessionalId} not reactivated in business {BusinessId}: limit reached", request.ProfessionalId, request.BusinessId);
        }
    }

    private void NotFound(string resource, Guid id)
    {
        metrics.ProfessionalStatusChanged(StatusAction.Reactivate, StatusOutcome.NotFound);
        logger.LogInformation("Professional not reactivated: {Resource} {ResourceId} not found", resource, id);
    }
}
