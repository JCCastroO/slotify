using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Application;

public sealed record UnassignService(Guid OwnerId, Guid BusinessId, Guid ProfessionalId, Guid ServiceId) : IRequest<Result>;

internal sealed class UnassignServiceHandler(
    IBusinessRepository businesses,
    IProfessionalRepository professionals,
    IServiceRepository services,
    ICatalogUnitOfWork unitOfWork,
    CatalogMetrics metrics,
    ILogger<UnassignServiceHandler> logger) : IRequestHandler<UnassignService, Result>
{
    public async Task<Result> Handle(UnassignService request, CancellationToken cancellationToken)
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

        var service = await services.GetByIdAsync(request.ServiceId, cancellationToken);
        if (service is null || service.BusinessId != business.Id)
        {
            return NotFound(CatalogErrors.ServiceNotFound, "service", request.ServiceId);
        }

        if (!professional.UnassignService(service.Id))
        {
            return NotAssigned(professional.Id, service.Id);
        }

        var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        if (!saved.IsSuccess)
        {
            return ReferenceEquals(saved.Exception, CatalogErrors.ServiceAlreadyUnassigned)
                ? NotAssigned(professional.Id, service.Id)
                : saved;
        }

        metrics.ServiceUnassigned(ServiceUnassignmentOutcome.Success);
        logger.LogInformation("Service {ServiceId} unassigned from professional {ProfessionalId}", service.Id, professional.Id);
        return Result.Success();
    }

    private Result NotFound(Exception error, string what, Guid id)
    {
        metrics.ServiceUnassigned(ServiceUnassignmentOutcome.NotFound);
        logger.LogInformation("Service not unassigned: {Resource} {ResourceId} not found", what, id);
        return Result.Error(error);
    }

    private Result NotAssigned(Guid professionalId, Guid serviceId)
    {
        metrics.ServiceUnassigned(ServiceUnassignmentOutcome.NotAssigned);
        logger.LogInformation("Service {ServiceId} was not assigned to professional {ProfessionalId}", serviceId, professionalId);
        return Result.Success();
    }
}
