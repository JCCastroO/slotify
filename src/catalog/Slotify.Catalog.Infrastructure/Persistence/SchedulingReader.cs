using Microsoft.EntityFrameworkCore;
using Slotify.Catalog.Application;
using Slotify.Catalog.Contracts;
using Slotify.Catalog.Domain;
using ContractWorkingInterval = Slotify.Catalog.Contracts.WorkingInterval;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal sealed class SchedulingReader(CatalogDbContext context) : ISchedulingReader
{
    public async Task<SchedulingReadResult> ReadAsync(SchedulingQuery query, CancellationToken cancellationToken)
    {
        var head = await ReadBusinessAndServiceAsync(query, cancellationToken);
        if (head is null)
        {
            return SchedulingReadResult.Failed(SchedulingReadStatus.BusinessNotFound);
        }

        if (head.Service is null)
        {
            return SchedulingReadResult.Failed(SchedulingReadStatus.ServiceNotFound);
        }

        if (!head.Service.IsActive)
        {
            return SchedulingReadResult.Failed(SchedulingReadStatus.ServiceInactive);
        }

        var professionals = await ReadProfessionalsAsync(query, cancellationToken);
        if (query.ProfessionalId is not null)
        {
            var failure = CheckRequestedProfessional(professionals);
            if (failure is not null)
            {
                return SchedulingReadResult.Failed(failure.Value);
            }
        }

        var daysOff = await ReadDaysOffAsync(query, professionals, cancellationToken);
        var schedules = professionals
            .Select(professional => new ProfessionalSchedule(
                professional.Id,
                professional.Intervals,
                daysOff.TryGetValue(professional.Id, out var ranges) ? ranges : []))
            .ToList();

        var service = head.Service;
        var snapshot = new ServiceSnapshot(
            service.Id,
            service.Name.Value,
            service.Duration.Minutes,
            service.Price.InCents,
            service.Price.Currency,
            service.IsActive);
        return SchedulingReadResult.Found(new SchedulingData(head.TimeZone.Value, snapshot, schedules));
    }

    private static SchedulingReadStatus? CheckRequestedProfessional(List<ProfessionalRow> professionals) =>
        professionals switch
        {
            [] => SchedulingReadStatus.ProfessionalNotFound,
            [{ IsActive: false }] => SchedulingReadStatus.ProfessionalInactive,
            [{ OffersService: false }] => SchedulingReadStatus.ProfessionalDoesNotOfferService,
            _ => null,
        };

    private async Task<BusinessAndService?> ReadBusinessAndServiceAsync(SchedulingQuery query, CancellationToken cancellationToken) =>
        await (
            from business in context.Businesses.AsNoTracking()
            where business.Id == query.BusinessId
            from service in context.Services.AsNoTracking()
                .Where(candidate => candidate.BusinessId == business.Id && candidate.Id == query.ServiceId)
                .DefaultIfEmpty()
            select new BusinessAndService(business.TimeZone, service))
            .FirstOrDefaultAsync(cancellationToken);

    private async Task<List<ProfessionalRow>> ReadProfessionalsAsync(SchedulingQuery query, CancellationToken cancellationToken)
    {
        var links = context.Set<ProfessionalService>().AsNoTracking();
        var candidates = context.Professionals.AsNoTracking().Where(professional => professional.BusinessId == query.BusinessId);
        candidates = query.ProfessionalId is { } professionalId
            ? candidates.Where(professional => professional.Id == professionalId)
            : candidates.Where(professional => professional.IsActive
                && links.Any(link => link.ProfessionalId == professional.Id && link.ServiceId == query.ServiceId));

        var rows = await candidates
            .OrderBy(professional => professional.Id)
            .Select(professional => new
            {
                professional.Id,
                professional.IsActive,
                OffersService = links.Any(link => link.ProfessionalId == professional.Id && link.ServiceId == query.ServiceId),
                Intervals = context.WorkingIntervals
                    .Where(interval => interval.ProfessionalId == professional.Id)
                    .Select(interval => new { interval.Day, interval.Start, interval.End })
                    .ToList(),
            })
            .ToListAsync(cancellationToken);

        return rows
            .Select(row => new ProfessionalRow(
                row.Id,
                row.IsActive,
                row.OffersService,
                row.Intervals
                    .OrderBy(interval => interval.Day)
                    .ThenBy(interval => interval.Start)
                    .Select(interval => new ContractWorkingInterval(interval.Day, interval.Start, interval.End))
                    .ToList()))
            .ToList();
    }

    private async Task<Dictionary<Guid, List<DayOffRange>>> ReadDaysOffAsync(
        SchedulingQuery query,
        List<ProfessionalRow> professionals,
        CancellationToken cancellationToken)
    {
        if (professionals.Count == 0)
        {
            return [];
        }

        var ids = professionals.Select(professional => professional.Id).ToArray();
        var rows = await context.DaysOff
            .AsNoTracking()
            .Where(dayOff => dayOff.BusinessId == query.BusinessId
                && ids.Contains(dayOff.ProfessionalId)
                && dayOff.StartDate <= query.To
                && dayOff.EndDate >= query.From)
            .OrderBy(dayOff => dayOff.StartDate)
            .Select(dayOff => new { dayOff.ProfessionalId, dayOff.StartDate, dayOff.EndDate })
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(row => row.ProfessionalId)
            .ToDictionary(
                group => group.Key,
                group => group.Select(row => new DayOffRange(row.StartDate, row.EndDate)).ToList());
    }

    private sealed record BusinessAndService(BusinessTimeZone TimeZone, Service? Service);

    private sealed record ProfessionalRow(Guid Id, bool IsActive, bool OffersService, IReadOnlyList<ContractWorkingInterval> Intervals);
}
