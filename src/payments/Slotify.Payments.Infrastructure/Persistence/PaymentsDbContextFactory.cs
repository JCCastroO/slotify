using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Slotify.Payments.Infrastructure.Persistence;

internal sealed class PaymentsDbContextFactory : IDesignTimeDbContextFactory<PaymentsDbContext>
{
    private const string DesignTimeConnectionString =
        "Host=localhost;Database=slotify;Username=postgres;Password=design-time-only";

    public PaymentsDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<PaymentsDbContext>();
        builder.UsePaymentsNpgsql(DesignTimeConnectionString);

        return new PaymentsDbContext(builder.Options);
    }
}
