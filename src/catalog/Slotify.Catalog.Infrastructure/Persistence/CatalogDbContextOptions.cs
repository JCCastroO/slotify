using Microsoft.EntityFrameworkCore;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal static class CatalogDbContextOptions
{
    public static DbContextOptionsBuilder UseCatalogNpgsql(this DbContextOptionsBuilder builder, string? connectionString) =>
        builder.UseNpgsql(
            connectionString,
            npgsql => npgsql.MigrationsHistoryTable(CatalogDbContext.MigrationsHistoryTable, CatalogDbContext.Schema));
}
