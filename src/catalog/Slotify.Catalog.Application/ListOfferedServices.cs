using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Application;

public sealed record OfferedProfessional(Guid Id, string Name);

public sealed record OfferedService(Guid Id, string Name, int DurationMinutes, int PriceInCents, string Currency, IReadOnlyList<OfferedProfessional> Professionals);

public sealed record OfferedServices(Guid BusinessId, IReadOnlyList<OfferedService> Services);

public sealed record ListOfferedServices(Guid BusinessId) : IRequest<Result<OfferedServices>>;

internal sealed class ListOfferedServicesHandler(
    IOfferedServicesReader reader,
    CatalogMetrics metrics,
    ILogger<ListOfferedServicesHandler> logger) : IRequestHandler<ListOfferedServices, Result<OfferedServices>>
{
    public async Task<Result<OfferedServices>> Handle(ListOfferedServices request, CancellationToken cancellationToken)
    {
        var offered = await reader.ReadAsync(request.BusinessId, cancellationToken);
        if (offered is null)
        {
            metrics.OfferedServicesRead(ReadOutcome.NotFound);
            logger.LogInformation("Offered services not listed: business {BusinessId} not found", request.BusinessId);
            return Result.Error<OfferedServices>(CatalogErrors.BusinessNotFound);
        }

        metrics.OfferedServicesRead(ReadOutcome.Found);
        logger.LogInformation("Listed {Count} offered services of business {BusinessId}", offered.Services.Count, offered.BusinessId);
        return Result.Success(offered);
    }
}
