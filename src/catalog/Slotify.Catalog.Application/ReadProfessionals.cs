using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Application;

public sealed record ProfessionalDetails(Guid Id, Guid BusinessId, string Name, bool IsActive, IReadOnlyCollection<Guid> ServiceIds);

public sealed record ListProfessionals(Guid OwnerId, Guid BusinessId, bool? IsActive = null) : IRequest<Result<IReadOnlyList<ProfessionalDetails>>>;

public sealed record GetProfessional(Guid OwnerId, Guid BusinessId, Guid ProfessionalId) : IRequest<Result<ProfessionalDetails>>;

internal sealed class ListProfessionalsHandler(
    IBusinessRepository businesses,
    IProfessionalRepository professionals,
    CatalogMetrics metrics,
    ILogger<ListProfessionalsHandler> logger) : IRequestHandler<ListProfessionals, Result<IReadOnlyList<ProfessionalDetails>>>
{
    public async Task<Result<IReadOnlyList<ProfessionalDetails>>> Handle(ListProfessionals request, CancellationToken cancellationToken)
    {
        var business = await businesses.GetByIdAsync(request.BusinessId, cancellationToken);
        if (business is null || business.OwnerId != request.OwnerId)
        {
            metrics.ProfessionalListed(ReadOutcome.NotFound);
            logger.LogInformation("Professionals not listed: business {BusinessId} not found for owner {OwnerId}", request.BusinessId, request.OwnerId);
            return Result.Error<IReadOnlyList<ProfessionalDetails>>(CatalogErrors.BusinessNotFound);
        }

        var items = await professionals.ListByBusinessAsync(business.Id, request.IsActive, cancellationToken);
        metrics.ProfessionalListed(ReadOutcome.Found);
        logger.LogInformation("Listed {Count} professionals of business {BusinessId}", items.Count, business.Id);
        return Result.Success<IReadOnlyList<ProfessionalDetails>>(items.Select(ProfessionalMapping.ToDetails).ToList());
    }
}

internal sealed class GetProfessionalHandler(
    IBusinessRepository businesses,
    IProfessionalRepository professionals,
    CatalogMetrics metrics,
    ILogger<GetProfessionalHandler> logger) : IRequestHandler<GetProfessional, Result<ProfessionalDetails>>
{
    public async Task<Result<ProfessionalDetails>> Handle(GetProfessional request, CancellationToken cancellationToken)
    {
        var business = await businesses.GetByIdAsync(request.BusinessId, cancellationToken);
        if (business is null || business.OwnerId != request.OwnerId)
        {
            metrics.ProfessionalRead(ReadOutcome.NotFound);
            logger.LogInformation("Professional not read: business {BusinessId} not found for owner {OwnerId}", request.BusinessId, request.OwnerId);
            return Result.Error<ProfessionalDetails>(CatalogErrors.BusinessNotFound);
        }

        var professional = await professionals.GetByIdAsync(request.ProfessionalId, cancellationToken);
        if (professional is null || professional.BusinessId != business.Id)
        {
            metrics.ProfessionalRead(ReadOutcome.NotFound);
            logger.LogInformation("Professional {ProfessionalId} not found in business {BusinessId}", request.ProfessionalId, business.Id);
            return Result.Error<ProfessionalDetails>(CatalogErrors.ProfessionalNotFound);
        }

        metrics.ProfessionalRead(ReadOutcome.Found);
        logger.LogInformation("Professional {ProfessionalId} read from business {BusinessId}", professional.Id, business.Id);
        return Result.Success(ProfessionalMapping.ToDetails(professional));
    }
}

internal static class ProfessionalMapping
{
    public static ProfessionalDetails ToDetails(Professional professional) =>
        new(professional.Id, professional.BusinessId, professional.Name.Value, professional.IsActive, professional.ServiceIds);
}
