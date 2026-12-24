using Microsoft.EntityFrameworkCore;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal sealed class OfferedServicesReader(CatalogDbContext context) : IOfferedServicesReader
{
    public async Task<OfferedServices?> ReadAsync(Guid businessId, CancellationToken cancellationToken)
    {
        var rows = await (
            from business in context.Businesses.AsNoTracking()
            where business.Id == businessId
            from service in context.Services.AsNoTracking()
                .Where(candidate => candidate.BusinessId == business.Id && candidate.IsActive)
                .DefaultIfEmpty()
            select service)
            .ToListAsync(cancellationToken);

        if (rows.Count == 0)
        {
            return null;
        }

        var services = rows.OfType<Service>().ToList();
        var professionalsByService = services.Count == 0
            ? []
            : await ReadProfessionalsAsync(businessId, cancellationToken);

        return new OfferedServices(
            businessId,
            services
                .OrderBy(service => service.Name.Value, StringComparer.Ordinal)
                .ThenBy(service => service.Id)
                .Select(service => new OfferedService(
                    service.Id,
                    service.Name.Value,
                    service.Duration.Minutes,
                    service.Price.InCents,
                    service.Price.Currency,
                    professionalsByService.TryGetValue(service.Id, out var professionals) ? professionals : []))
                .ToList());
    }

    private async Task<Dictionary<Guid, IReadOnlyList<OfferedProfessional>>> ReadProfessionalsAsync(Guid businessId, CancellationToken cancellationToken)
    {
        var rows = await (
            from link in context.Set<ProfessionalService>().AsNoTracking()
            join professional in context.Professionals.AsNoTracking() on link.ProfessionalId equals professional.Id
            where link.BusinessId == businessId && professional.BusinessId == businessId && professional.IsActive
            select new { link.ServiceId, Professional = professional })
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(row => row.ServiceId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<OfferedProfessional>)group
                    .Select(row => new OfferedProfessional(row.Professional.Id, row.Professional.Name.Value))
                    .OrderBy(professional => professional.Name, StringComparer.Ordinal)
                    .ThenBy(professional => professional.Id)
                    .ToList());
    }
}
