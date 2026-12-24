using System.Globalization;
using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Application;

public sealed record ListDaysOff(Guid OwnerId, Guid BusinessId, Guid ProfessionalId, string? From, string? To)
    : IRequest<Result<IReadOnlyList<DayOff>>>;

internal sealed class ListDaysOffHandler(
    IBusinessRepository businesses,
    IProfessionalRepository professionals,
    IDayOffRepository daysOff,
    CatalogMetrics metrics,
    ILogger<ListDaysOffHandler> logger) : IRequestHandler<ListDaysOff, Result<IReadOnlyList<DayOff>>>
{
    private const string DateFormat = "yyyy-MM-dd";

    public async Task<Result<IReadOnlyList<DayOff>>> Handle(ListDaysOff request, CancellationToken cancellationToken)
    {
        var business = await businesses.GetByIdAsync(request.BusinessId, cancellationToken);
        if (business is null || business.OwnerId != request.OwnerId)
        {
            return NotFound("business", request.BusinessId, CatalogErrors.BusinessNotFound);
        }

        var professional = await professionals.GetByIdAsync(request.ProfessionalId, cancellationToken);
        if (professional is null || professional.BusinessId != business.Id)
        {
            return NotFound("professional", request.ProfessionalId, CatalogErrors.ProfessionalNotFound);
        }

        var fieldErrors = new Dictionary<string, string[]>();
        var fromValid = TryParse(request.From, out var from);
        var toValid = TryParse(request.To, out var to);
        if (!fromValid)
        {
            fieldErrors["from"] = [CatalogErrors.DayOffDateMessage];
        }

        if (!toValid)
        {
            fieldErrors["to"] = [CatalogErrors.DayOffDateMessage];
        }

        if (fieldErrors.Count == 0 && !DayOff.IsValidRange(from, to))
        {
            fieldErrors["to"] = [CatalogErrors.DayOffFilterRangeMessage];
        }

        if (fieldErrors.Count > 0)
        {
            metrics.DaysOffListed(DayOffListOutcome.Invalid);
            logger.LogInformation("Days off not listed for professional {ProfessionalId}: invalid range", professional.Id);
            return Result.Error<IReadOnlyList<DayOff>>(CatalogErrors.DayOffRangeInvalid(fieldErrors));
        }

        var items = await daysOff.ListAsync(business.Id, professional.Id, from, to, cancellationToken);
        metrics.DaysOffListed(DayOffListOutcome.Success);
        logger.LogInformation("Listed {Count} days off of professional {ProfessionalId}", items.Count, professional.Id);
        return Result.Success(items);
    }

    private static bool TryParse(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private Result<IReadOnlyList<DayOff>> NotFound(string resource, Guid id, CatalogException error)
    {
        metrics.DaysOffListed(DayOffListOutcome.NotFound);
        logger.LogInformation("Days off not listed: {Resource} {ResourceId} not found", resource, id);
        return Result.Error<IReadOnlyList<DayOff>>(error);
    }
}
