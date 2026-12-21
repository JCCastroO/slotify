using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Slotify.Notifications.Tests;

internal static class ApiFactory
{
    public static WebApplicationFactory<Program> Create(string environment, string? connectionString = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            if (connectionString is not null)
            {
                builder.UseSetting("ConnectionStrings:slotify", connectionString);
            }
        });
}
