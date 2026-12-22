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
        await using var transaction = await transactions.BeginAsync(cancellationToken);

        var business = await businesses.GetOwnedForUpdateAsync(request.BusinessId, request.OwnerId, cancellationToken);
        if (business is null)
        {
            return NotFound(CatalogErrors.BusinessNotFound, "business", request.BusinessId);
        }

        var professional = await professionals.GetByIdAsync(request.ProfessionalId, cancellationToken);
        if (professional is null || professional.BusinessId != business.Id)
        {
            return NotFound(CatalogErrors.ProfessionalNotFound, "professional", request.ProfessionalId);
        }

        if (professional.IsActive)
        {
            metrics.ProfessionalStatusChanged(StatusAction.Reactivate, StatusOutcome.Unchanged);
            logger.LogInformation("Professional {ProfessionalId} already active in business {BusinessId}", professional.Id, business.Id);
            return Result.Success();
        }

        if (await professionals.CountActiveByBusinessAsync(business.Id, cancellationToken) >= Professional.MaxPerBusiness)
        {
            metrics.ProfessionalStatusChanged(StatusAction.Reactivate, StatusOutcome.LimitReached);
            logger.LogInformation("Professional {ProfessionalId} not reactivated in business {BusinessId}: limit reached", professional.Id, business.Id);
            return Result.Error(CatalogErrors.ProfessionalLimitReached);
        }

        professional.Reactivate();

        var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        if (!saved.IsSuccess)
        {
            return saved;
        }

        await transaction.CommitAsync(cancellationToken);

        metrics.ProfessionalStatusChanged(StatusAction.Reactivate, StatusOutcome.Success);
        logger.LogInformation("Professional {ProfessionalId} reactivated in business {BusinessId}", professional.Id, business.Id);
        return Result.Success();
    }

    private Result NotFound(Exception error, string resource, Guid id)
    {
        metrics.ProfessionalStatusChanged(StatusAction.Reactivate, StatusOutcome.NotFound);
        logger.LogInformation("Professional not reactivated: {Resource} {ResourceId} not found", resource, id);
        return Result.Error(error);
    }
}
