using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using System.Diagnostics.Metrics;

namespace Slotify.Identity.Tests;

[Collection(PostgresCollection.Name)]
public class RegisterEndpointTests(PostgresFixture postgres)
{
    private const string Route = "/v1/identity/register";

    private const string Password = "Tr0ub4dor&3-horse";

    private async Task<(WebApplicationFactory<Program> Factory, string ConnectionString)> StartAsync(CapturingLoggerProvider? logs = null)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var factory = ApiFactory.Create(Environments.Development, connectionString);
        if (logs is not null)
        {
            factory = factory.WithWebHostBuilder(builder => builder.ConfigureLogging(logging => logging.AddProvider(logs)));
        }

        return (factory, connectionString);
    }

    [Fact]
    public async Task Valid_registration_returns_201_with_id_and_client_role_and_no_secret()
    {
        var (factory, _) = await StartAsync();
        await using var disposable = factory;
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(Route, new { email = "ana@example.com", password = Password });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        var body = JsonSerializer.Deserialize<JsonElement>(text);
        Assert.True(Guid.TryParse(body.GetProperty("id").GetString(), out var id));
        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal(["client"], body.GetProperty("roles").EnumerateArray().Select(role => role.GetString()));
        Assert.Equal(["id", "roles"], body.EnumerateObject().Select(property => property.Name).Order());
        Assert.DoesNotContain(Password, text);
        Assert.DoesNotContain("hash", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Password_is_stored_only_as_a_v3_hash_and_the_email_is_normalized()
    {
        var (factory, connectionString) = await StartAsync();
        await using var disposable = factory;
        using var client = factory.CreateClient();

        await client.PostAsJsonAsync(Route, new { email = "  Ana@Example.COM ", password = Password });

        var (email, hash) = await ReadSingleUserAsync(connectionString);
        Assert.Equal("ana@example.com", email);
        Assert.DoesNotContain(Password, hash);
        var bytes = Convert.FromBase64String(hash);
        Assert.Equal(0x01, bytes[0]);
        Assert.Equal(210_000u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(5)));
    }

    [Fact]
    public async Task A_role_in_the_payload_has_no_effect()
    {
        var (factory, connectionString) = await StartAsync();
        await using var disposable = factory;
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(Route, new { email = "eve@example.com", password = Password, role = "owner", roles = new[] { "owner", "professional" } });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["client"], body.GetProperty("roles").EnumerateArray().Select(role => role.GetString()));
        Assert.Equal(["client"], await ReadRolesAsync(connectionString));
    }

    [Theory]
    [InlineData("ana@example.com")]
    [InlineData("ANA@EXAMPLE.COM")]
    [InlineData("  Ana@Example.com  ")]
    public async Task Existing_email_in_any_case_returns_409_email_taken(string second)
    {
        var (factory, connectionString) = await StartAsync();
        await using var disposable = factory;
        using var client = factory.CreateClient();
        await client.PostAsJsonAsync(Route, new { email = "ana@example.com", password = Password });

        var response = await client.PostAsJsonAsync(Route, new { email = second, password = Password });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("identity.conflict.email_taken", body.GetProperty("code").GetString());
        Assert.Equal(1L, await CountUsersAsync(connectionString));
    }

    [Fact]
    public async Task Parallel_registrations_of_the_same_email_give_one_201_the_rest_409_one_row_and_no_500()
    {
        var (factory, connectionString) = await StartAsync();
        await using var disposable = factory;
        using var client = factory.CreateClient();
        await client.GetAsync("/health/live");

        var emails = Enumerable.Range(0, 16).Select(i => i % 2 == 0 ? "race@example.com" : "RACE@Example.com").ToList();
        var responses = await Task.WhenAll(emails.Select(email =>
            Task.Run(() => client.PostAsJsonAsync(Route, new { email, password = Password }))));

        var statuses = responses.Select(response => (int)response.StatusCode).ToList();
        Assert.Equal(1, statuses.Count(status => status == 201));
        Assert.Equal(15, statuses.Count(status => status == 409));
        Assert.DoesNotContain(statuses, status => status >= 500);
        Assert.Equal(1L, await CountUsersAsync(connectionString));
    }

    [Fact]
    public async Task Invalid_email_and_password_return_400_with_both_fields_reported()
    {
        var (factory, connectionString) = await StartAsync();
        await using var disposable = factory;
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(Route, new { email = "nope", password = "short" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["email", "password"], body.GetProperty("errors").EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal("identity.validation.registration_invalid", body.GetProperty("code").GetString());
        Assert.Equal(0L, await CountUsersAsync(connectionString));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("")]
    public async Task Missing_fields_or_empty_body_return_400_for_both_fields(string json)
    {
        var (factory, _) = await StartAsync();
        await using var disposable = factory;
        using var client = factory.CreateClient();

        var response = await client.PostAsync(Route, new StringContent(json, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["email", "password"], body.GetProperty("errors").EnumerateObject().Select(property => property.Name).Order());
    }

    [Theory]
    [InlineData(11, 400)]
    [InlineData(12, 201)]
    [InlineData(128, 201)]
    [InlineData(129, 400)]
    public async Task Password_length_limits_are_enforced_over_http(int length, int status)
    {
        var (factory, _) = await StartAsync();
        await using var disposable = factory;
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(Route, new { email = "len@example.com", password = new string('p', length) });

        Assert.Equal(status, (int)response.StatusCode);
    }

    [Fact]
    public async Task Logs_never_contain_the_password_or_the_email_across_success_duplicate_and_invalid()
    {
        var logs = new CapturingLoggerProvider();
        var (factory, _) = await StartAsync(logs);
        await using var disposable = factory;
        using var client = factory.CreateClient();
        const string secret = "Sup3r-Secret-Passw0rd!";

        await client.PostAsJsonAsync(Route, new { email = "private.person@example.com", password = secret });
        await client.PostAsJsonAsync(Route, new { email = "Private.Person@example.com", password = secret });
        await client.PostAsJsonAsync(Route, new { email = "private.person-at-example", password = "tiny" });

        var text = logs.All();
        Assert.Contains("registered", text);
        Assert.DoesNotContain(secret, text);
        Assert.DoesNotContain("private.person", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Counter_outcomes_are_exported_through_the_Slotify_Identity_meter_registered_in_service_defaults()
    {
        var exported = new List<(string Name, string Meter, string Outcome)>();
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var factory = ApiFactory.Create(Environments.Development, connectionString)
            .WithWebHostBuilder(builder => builder.ConfigureServices(services =>
                services.ConfigureOpenTelemetryMeterProvider((_, metrics) =>
                    metrics.AddReader(new BaseExportingMetricReader(new CapturingMetricExporter(exported))))));
        using var client = factory.CreateClient();

        await client.PostAsJsonAsync(Route, new { email = "m@example.com", password = Password });
        await client.PostAsJsonAsync(Route, new { email = "m@example.com", password = Password });
        await client.PostAsJsonAsync(Route, new { email = "x", password = "y" });
        Assert.True(factory.Services.GetRequiredService<MeterProvider>().ForceFlush(10_000));

        lock (exported)
        {
            foreach (var outcome in new[] { "success", "duplicate", "invalid" })
            {
                Assert.Contains(("slotify.identity.registrations", "Slotify.Identity", outcome), exported);
            }
        }
    }

    [Fact]
    public async Task Counter_counts_one_per_outcome_through_the_endpoint()
    {
        var (factory, _) = await StartAsync();
        await using var disposable = factory;
        using var client = factory.CreateClient();
        using var listener = new OutcomeListener(factory.Services.GetRequiredService<IMeterFactory>());

        await client.PostAsJsonAsync(Route, new { email = "c@example.com", password = Password });
        await client.PostAsJsonAsync(Route, new { email = "C@example.com", password = Password });
        await client.PostAsJsonAsync(Route, new { email = "c", password = Password });

        Assert.Equal([("success", 1L), ("duplicate", 1L), ("invalid", 1L)], listener.Outcomes);
    }

    [Fact]
    public async Task Swagger_lists_the_route_with_201_400_and_409()
    {
        var (factory, _) = await StartAsync();
        await using var disposable = factory;
        using var client = factory.CreateClient();

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        var responses = document.GetProperty("paths").GetProperty(Route).GetProperty("post").GetProperty("responses");
        foreach (var status in new[] { "201", "400", "409", "429" })
        {
            Assert.True(responses.TryGetProperty(status, out _), $"Missing response {status}");
        }
    }

    [Fact]
    public void Endpoint_declares_201_400_409_429_and_500()
    {
        using var factory = ApiFactory.Create(Environments.Production);
        var endpoint = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == Route);

        var produced = endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>().Select(m => m.StatusCode);

        Assert.Equal([201, 400, 409, 429, 500], produced.Order());
    }

    private static async Task<long> CountUsersAsync(string connectionString) =>
        (long)(await Scalar(connectionString, "SELECT count(*) FROM identity.users"))!;

    private static async Task<(string Email, string Hash)> ReadSingleUserAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT email, password_hash FROM identity.users", connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetString(0), reader.GetString(1));
    }

    private static async Task<List<string>> ReadRolesAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT role FROM identity.user_roles", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var roles = new List<string>();
        while (await reader.ReadAsync())
        {
            roles.Add(reader.GetString(0));
        }

        return roles;
    }

    private static async Task<object?> Scalar(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }
}

file sealed class CapturingMetricExporter(List<(string, string, string)> exported) : BaseExporter<Metric>
{
    public override ExportResult Export(in Batch<Metric> batch)
    {
        foreach (var metric in batch)
        {
            foreach (ref readonly var point in metric.GetMetricPoints())
            {
                var outcome = "";
                foreach (var tag in point.Tags)
                {
                    if (tag.Key == "outcome") outcome = (string)tag.Value!;
                }

                lock (exported)
                {
                    exported.Add((metric.Name, metric.MeterName, outcome));
                }
            }
        }

        return ExportResult.Success;
    }
}
