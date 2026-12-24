using Microsoft.EntityFrameworkCore;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal sealed class ProfessionalRepository(CatalogDbContext context) : IProfessionalRepository
{
    public void Add(Professional professional) => context.Professionals.Add(professional);

    public Task<Professional?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        context.Professionals.Include("_services").FirstOrDefaultAsync(professional => professional.Id == id, cancellationToken);

    public Task<Professional?> GetForUpdateAsync(Guid businessId, Guid professionalId, CancellationToken cancellationToken) =>
        context.Professionals
            .FromSql($"SELECT * FROM catalog.professionals WHERE business_id = {businessId} AND id = {professionalId} FOR NO KEY UPDATE")
            .AsTracking()
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<Professional>> ListByBusinessAsync(Guid businessId, bool? isActive, CancellationToken cancellationToken) =>
        await context.Professionals
            .Where(professional => professional.BusinessId == businessId && (isActive == null || professional.IsActive == isActive))
            .OrderBy(professional => professional.Name)
            .ThenBy(professional => professional.Id)
            .ToListAsync(cancellationToken);

    public Task<int> CountActiveByBusinessAsync(Guid businessId, CancellationToken cancellationToken) =>
        context.Professionals.CountAsync(professional => professional.BusinessId == businessId && professional.IsActive, cancellationToken);
}
