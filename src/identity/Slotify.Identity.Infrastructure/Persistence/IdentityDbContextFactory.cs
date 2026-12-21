using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Slotify.Identity.Infrastructure.Persistence;

internal sealed class IdentityDbContextFactory : IDesignTimeDbContextFactory<IdentityDbContext>
{
    private const string DesignTimeConnectionString =
        "Host=localhost;Database=slotify;Username=postgres;Password=design-time-only";

    public IdentityDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<IdentityDbContext>();
        builder.UseIdentityNpgsql(DesignTimeConnectionString);

        return new IdentityDbContext(builder.Options);
    }
}
