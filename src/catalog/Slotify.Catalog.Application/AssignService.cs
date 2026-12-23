using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Application;

public sealed record AssignService(Guid OwnerId, Guid BusinessId, Guid ProfessionalId, Guid ServiceId) : IRequest<Result>;

internal sealed class AssignServiceHandler(
    IBusinessRepository businesses,
    IProfessionalRepository professionals,
    IServiceRepository services,
    ICatalogUnitOfWork unitOfWork,
    CatalogMetrics metrics,
    ILogger<AssignServiceHandler> logger) : IRequestHandler<AssignService, Result>
{
    public async Task<Result> Handle(AssignService request, CancellationToken cancellationToken)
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

        if (professional.ServiceIds.Contains(service.Id))
        {
            return AlreadyAssigned(professional.Id, service.Id);
        }

        var assigned = professional.AssignService(service);
        if (!assigned.IsSuccess)
        {
            return assigned.Exception is CatalogException { Code: "catalog.conflict.service_inactive" or "catalog.conflict.professional_inactive" }
                ? Inactive(assigned.Exception, professional.Id, service.Id)
                : NotFound(assigned.Exception!, "service", request.ServiceId);
        }

        var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        if (!saved.IsSuccess)
        {
            return ReferenceEquals(saved.Exception, CatalogErrors.ServiceAlreadyAssigned)
                ? AlreadyAssigned(professional.Id, service.Id)
                : saved;
        }

        metrics.ServiceAssigned(ServiceAssignmentOutcome.Success);
        logger.LogInformation("Service {ServiceId} assigned to professional {ProfessionalId}", service.Id, professional.Id);
        return Result.Success();
    }

    private Result NotFound(Exception error, string what, Guid id)
    {
        metrics.ServiceAssigned(ServiceAssignmentOutcome.NotFound);
        logger.LogInformation("Service not assigned: {Resource} {ResourceId} not found", what, id);
        return Result.Error(error);
    }

    private Result Inactive(Exception error, Guid professionalId, Guid serviceId)
    {
        metrics.ServiceAssigned(ServiceAssignmentOutcome.Inactive);
        logger.LogInformation("Service {ServiceId} not assigned to professional {ProfessionalId}: {Code}", serviceId, professionalId, ((CatalogException)error).Code);
        return Result.Error(error);
    }

    private Result AlreadyAssigned(Guid professionalId, Guid serviceId)
    {
        metrics.ServiceAssigned(ServiceAssignmentOutcome.AlreadyAssigned);
        logger.LogInformation("Service {ServiceId} was already assigned to professional {ProfessionalId}", serviceId, professionalId);
        return Result.Success();
    }
}
