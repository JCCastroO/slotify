using System.Globalization;
using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Application;

public sealed record AddDayOff(Guid OwnerId, Guid BusinessId, Guid ProfessionalId, string? StartDate, string? EndDate)
    : IRequest<Result<DayOff>>;

internal sealed class AddDayOffHandler(
    IBusinessRepository businesses,
    IProfessionalRepository professionals,
    IDayOffRepository daysOff,
    ICatalogUnitOfWork unitOfWork,
    ICatalogTransactions transactions,
    CatalogMetrics metrics,
    ILogger<AddDayOffHandler> logger) : IRequestHandler<AddDayOff, Result<DayOff>>
{
    private const string DateFormat = "yyyy-MM-dd";

    public async Task<Result<DayOff>> Handle(AddDayOff request, CancellationToken cancellationToken)
    {
        var result = await transactions.ExecuteAsync(
            ct => AddAsync(request, ct),
            VerifyAddedAsync,
            cancellationToken);

        Record(request, result);
        return result;
    }

    private static bool TryParse(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private async Task<bool> VerifyAddedAsync(DayOff added, CancellationToken cancellationToken) =>
        await daysOff.ExistsAsync(added.Id, cancellationToken);

    private async Task<Result<DayOff>> AddAsync(AddDayOff request, CancellationToken cancellationToken)
    {
        var business = await businesses.GetByIdAsync(request.BusinessId, cancellationToken);
        if (business is null || business.OwnerId != request.OwnerId)
        {
            return Result.Error<DayOff>(CatalogErrors.BusinessNotFound);
        }

        var professional = await professionals.GetByIdAsync(request.ProfessionalId, cancellationToken);
        if (professional is null || professional.BusinessId != business.Id)
        {
            return Result.Error<DayOff>(CatalogErrors.ProfessionalNotFound);
        }

        var fieldErrors = new Dictionary<string, string[]>();
        var startValid = TryParse(request.StartDate, out var startDate);
        var endValid = TryParse(request.EndDate, out var endDate);
        if (!startValid)
        {
            fieldErrors["startDate"] = [CatalogErrors.DayOffDateMessage];
        }

        if (!endValid)
        {
            fieldErrors["endDate"] = [CatalogErrors.DayOffDateMessage];
        }

        if (fieldErrors.Count > 0)
        {
            return Result.Error<DayOff>(CatalogErrors.DayOffInvalid(fieldErrors));
        }

        var created = DayOff.Create(business.Id, professional.Id, startDate, endDate);
        if (!created.TryGetValue(out var dayOff))
        {
            return created;
        }

        daysOff.Add(dayOff);
        var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        return saved.IsSuccess ? Result.Success(dayOff) : Result.Error<DayOff>(saved.Exception!);
    }

    private void Record(AddDayOff request, Result<DayOff> result)
    {
        if (result.TryGetValue(out var added))
        {
            metrics.DayOffAdded(DayOffAddOutcome.Success);
            logger.LogInformation("Day off {DayOffId} added to professional {ProfessionalId}", added.Id, added.ProfessionalId);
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
        else if (error is CatalogException { Category: "validation" })
        {
            metrics.DayOffAdded(DayOffAddOutcome.Invalid);
            logger.LogInformation("Day off not added to professional {ProfessionalId}: invalid range", request.ProfessionalId);
        }
        else if (ReferenceEquals(error, CatalogErrors.DayOffOverlap))
        {
            metrics.DayOffAdded(DayOffAddOutcome.Overlap);
            logger.LogInformation("Day off not added to professional {ProfessionalId}: overlaps an existing day off", request.ProfessionalId);
        }
    }

    private void NotFound(string resource, Guid id)
    {
        metrics.DayOffAdded(DayOffAddOutcome.NotFound);
        logger.LogInformation("Day off not added: {Resource} {ResourceId} not found", resource, id);
    }
}
