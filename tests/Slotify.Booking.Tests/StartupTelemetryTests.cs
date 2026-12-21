using System.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;
using OpenTelemetry.Trace;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class StartupTelemetryTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Development_startup_migration_spans_go_through_the_apps_tracing_pipeline()
    {
        var spans = new List<(string Source, string? Statement)>();
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var factory = ApiFactory.Create(Environments.Development, connectionString)
            .WithWebHostBuilder(builder => builder.ConfigureServices(services =>
                services.ConfigureOpenTelemetryTracerProvider((_, tracing) => tracing.AddProcessor(new Recorder(spans)))));

        using var client = factory.CreateClient();

        lock (spans)
        {
            Assert.Contains(spans, span => span.Source == "Npgsql" && span.Statement?.Contains("__EFMigrationsHistory") == true);
        }
    }

    [Fact]
    public void Development_startup_fails_when_the_slotify_connection_string_is_missing()
    {
        using var factory = ApiFactory.Create(Environments.Development);

        Assert.ThrowsAny<Exception>(() => factory.CreateClient());
    }

    private sealed class Recorder(List<(string, string?)> spans) : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity data)
        {
            lock (spans)
            {
                spans.Add((data.Source.Name, (string?)(data.GetTagItem("db.query.text") ?? data.GetTagItem("db.statement"))));
            }
        }
    }
}
