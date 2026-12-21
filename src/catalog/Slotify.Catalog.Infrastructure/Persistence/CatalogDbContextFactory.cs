using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal sealed class CatalogDbContextFactory : IDesignTimeDbContextFactory<CatalogDbContext>
{
    private const string DesignTimeConnectionString =
        "Host=localhost;Database=slotify;Username=postgres;Password=design-time-only";

    public CatalogDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<CatalogDbContext>();
        builder.UseCatalogNpgsql(DesignTimeConnectionString);

        return new CatalogDbContext(builder.Options);
    }
}
