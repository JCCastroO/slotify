using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Application;

public sealed record DeactivateProfessional(Guid OwnerId, Guid BusinessId, Guid ProfessionalId) : IRequest<Result>;

internal sealed class DeactivateProfessionalHandler(
    IBusinessRepository businesses,
    IProfessionalRepository professionals,
    ICatalogUnitOfWork unitOfWork,
    CatalogMetrics metrics,
    ILogger<DeactivateProfessionalHandler> logger) : IRequestHandler<DeactivateProfessional, Result>
{
    public async Task<Result> Handle(DeactivateProfessional request, CancellationToken cancellationToken)
    {
        var business = await businesses.GetByIdAsync(request.BusinessId, cancellationToken);
        if (business is null || business.OwnerId != request.OwnerId)
        {
            return NotFound(CatalogErrors.BusinessNotFound, "business", request.BusinessId);
        }

        var professional = await professionals.GetByIdAsync(request.ProfessionalId, cancellationToken);
        if (professional is null || professional.BusinessId != business.Id)
        {
            return NotFound(CatalogErrors.ProfessionalNotFound, "professional", request.ProfessionalId);
        }

        if (!professional.Deactivate())
        {
            metrics.ProfessionalStatusChanged(StatusAction.Deactivate, StatusOutcome.Unchanged);
            logger.LogInformation("Professional {ProfessionalId} already inactive in business {BusinessId}", professional.Id, business.Id);
            return Result.Success();
        }

        var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        if (!saved.IsSuccess)
        {
            return saved;
        }

        metrics.ProfessionalStatusChanged(StatusAction.Deactivate, StatusOutcome.Success);
        logger.LogInformation("Professional {ProfessionalId} deactivated in business {BusinessId}", professional.Id, business.Id);
        return Result.Success();
    }

    private Result NotFound(Exception error, string resource, Guid id)
    {
        metrics.ProfessionalStatusChanged(StatusAction.Deactivate, StatusOutcome.NotFound);
        logger.LogInformation("Professional not deactivated: {Resource} {ResourceId} not found", resource, id);
        return Result.Error(error);
    }
}
