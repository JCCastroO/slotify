using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Application;

public sealed record EditedProfessional(Guid Id, Guid BusinessId, string Name, bool IsActive, IReadOnlyCollection<Guid> ServiceIds);

public sealed record EditProfessional(Guid OwnerId, Guid BusinessId, Guid ProfessionalId, string? Name)
    : IRequest<Result<EditedProfessional>>
{
    public override string ToString() =>
        $"{nameof(EditProfessional)} {{ OwnerId = {OwnerId}, BusinessId = {BusinessId}, ProfessionalId = {ProfessionalId} }}";
}

internal sealed class EditProfessionalHandler(
    IBusinessRepository businesses,
    IProfessionalRepository professionals,
    ICatalogUnitOfWork unitOfWork,
    CatalogMetrics metrics,
    ILogger<EditProfessionalHandler> logger) : IRequestHandler<EditProfessional, Result<EditedProfessional>>
{
    public async Task<Result<EditedProfessional>> Handle(EditProfessional request, CancellationToken cancellationToken)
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

        var renamed = professional.Rename(request.Name);
        if (!renamed.IsSuccess)
        {
            metrics.ProfessionalEdited(ProfessionalEditOutcome.Invalid);
            logger.LogInformation("Professional {ProfessionalId} not edited: invalid fields", professional.Id);
            return Result.Error<EditedProfessional>(renamed.Exception!);
        }

        var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        if (!saved.IsSuccess)
        {
            return Result.Error<EditedProfessional>(saved.Exception!);
        }

        metrics.ProfessionalEdited(ProfessionalEditOutcome.Success);
        logger.LogInformation("Professional {ProfessionalId} edited in business {BusinessId}", professional.Id, business.Id);
        return Result.Success(new EditedProfessional(
            professional.Id,
            professional.BusinessId,
            professional.Name.Value,
            professional.IsActive,
            professional.ServiceIds));
    }

    private Result<EditedProfessional> NotFound(Exception error, string resource, Guid id)
    {
        metrics.ProfessionalEdited(ProfessionalEditOutcome.NotFound);
        logger.LogInformation("Professional not edited: {Resource} {ResourceId} not found", resource, id);
        return Result.Error<EditedProfessional>(error);
    }
}
