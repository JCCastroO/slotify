using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Slotify.Identity.Contracts;

namespace Slotify.Identity.Tests;

[Collection(PostgresCollection.Name)]
public class OwnRoleEndpointTests(PostgresFixture postgres)
{
    private const string Password = "Tr0ub4dor&3-horse";

    private const string Email = "ana@example.com";

    private static string RoutePath(string role) => $"/v1/identity/me/roles/{role}";

    private async Task<(WebApplicationFactory<Program> Factory, string ConnectionString)> StartAsync(CapturingLoggerProvider? logs = null)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var factory = AuthTestHost.Create(Environments.Development, connectionString);
        if (logs is not null)
        {
            factory = factory.WithWebHostBuilder(builder => builder.ConfigureLogging(logging => logging.AddProvider(logs)));
        }

        return (factory, connectionString);
    }

    private static async Task<string> RegisterAsync(HttpClient client, string email = Email)
    {
        var registered = await (await client.PostAsJsonAsync("/v1/identity/register", new { email, password = Password }))
            .Content.ReadFromJsonAsync<JsonElement>();
        return registered.GetProperty("id").GetString()!;
    }

    private static async Task<string> SignInAsync(HttpClient client, string email = Email)
    {
        var signedIn = await (await client.PostAsJsonAsync("/v1/identity/sign-in", new { email, password = Password }))
            .Content.ReadFromJsonAsync<JsonElement>();
        return signedIn.GetProperty("accessToken").GetString()!;
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, string role, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, RoutePath(role));
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client.SendAsync(request);
    }

    private static async Task<string[]> RolesOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("roles").EnumerateArray().Select(role => role.GetString()!).Order().ToArray();

    private static async Task<List<string>> StoredRoles(string connectionString, string id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("select role from identity.user_roles where user_id = @id order by role", connection);
        command.Parameters.AddWithValue("id", Guid.Parse(id));
        var roles = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            roles.Add(reader.GetString(0));
        }

        return roles;
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("professional")]
    public async Task Adds_the_role_and_returns_all_roles(string role)
    {
        var (factory, connectionString) = await StartAsync();
        await using var _ = factory;
        using var client = factory.CreateClient();
        var id = await RegisterAsync(client);
        var token = await SignInAsync(client);

        var response = await PutAsync(client, role, token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["client", role], await RolesOf(response));
        Assert.Equal(["client", role], await StoredRoles(connectionString, id));
    }

    [Theory]
    [InlineData("client")]
    [InlineData("owner")]
    public async Task Repeating_or_asking_for_a_held_role_returns_200_and_changes_nothing(string role)
    {
        var (factory, connectionString) = await StartAsync();
        await using var _ = factory;
        using var client = factory.CreateClient();
        var id = await RegisterAsync(client);
        var token = await SignInAsync(client);
        await PutAsync(client, "owner", token);
        var before = await StoredRoles(connectionString, id);

        var response = await PutAsync(client, role, token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["client", "owner"], await RolesOf(response));
        Assert.Equal(before, await StoredRoles(connectionString, id));
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("Owner")]
    public async Task An_unknown_role_returns_400_with_the_unknown_role_code(string role)
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        await RegisterAsync(client);

        var response = await PutAsync(client, role, await SignInAsync(client));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("identity.validation.unknown_role", body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Without_a_token_returns_401()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();

        var response = await PutAsync(client, "owner", null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("unauthorized", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_valid_token_for_a_missing_user_returns_404()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();

        var response = await PutAsync(client, "owner", AuthTestHost.Token([IdentityRoles.Client]));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("identity.not_found.user", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task The_user_comes_only_from_the_token_and_another_account_is_untouched()
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await RegisterAsync(client);
        var bruno = await RegisterAsync(client, "bruno@example.com");
        var token = await SignInAsync(client);

        var request = new HttpRequestMessage(HttpMethod.Put, RoutePath("owner") + $"?id={bruno}&userId={bruno}")
        {
            Content = JsonContent.Create(new { id = bruno, userId = bruno }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("X-User-Id", bruno);
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["client", "owner"], await StoredRoles(connectionString, ana));
        Assert.Equal(["client"], await StoredRoles(connectionString, bruno));
    }

    [Fact]
    public async Task Parallel_requests_for_the_same_role_store_one_row_and_never_fail()
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var id = await RegisterAsync(client);
        var token = await SignInAsync(client);

        var responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => PutAsync(client, "owner", token)));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        foreach (var response in responses)
        {
            Assert.Contains("owner", await RolesOf(response));
        }

        Assert.Equal(["client", "owner"], await StoredRoles(connectionString, id));
    }

    [Fact]
    public async Task Parallel_requests_for_different_roles_keep_both()
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var id = await RegisterAsync(client);
        var token = await SignInAsync(client);

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => PutAsync(client, i % 2 == 0 ? "owner" : "professional", token)));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        Assert.Equal(["client", "owner", "professional"], await StoredRoles(connectionString, id));
    }

    [Fact]
    public async Task A_new_sign_in_carries_the_role_and_passes_its_policy_while_the_earlier_token_does_not()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        await RegisterAsync(client);
        var earlier = await SignInAsync(client);
        await PutAsync(client, "owner", earlier);

        var later = await SignInAsync(client);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthTestHost.Get("/test/owner", earlier))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(AuthTestHost.Get("/test/owner", later))).StatusCode);
    }

    [Fact]
    public async Task Swagger_documents_200_400_401_404_and_the_new_sign_in()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        var operation = document.GetProperty("paths").GetProperty("/v1/identity/me/roles/{role}").GetProperty("put");
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "200", "400", "401", "404" })
        {
            Assert.True(responses.TryGetProperty(status, out _), status);
        }

        Assert.Contains("sign in again", operation.GetProperty("description").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["Bearer"], operation.GetProperty("security").EnumerateArray().SelectMany(r => r.EnumerateObject()).Select(p => p.Name));
    }

    [Fact]
    public async Task The_counter_is_tagged_by_role_and_outcome_and_the_log_has_the_user_id_but_no_email()
    {
        var logs = new CapturingLoggerProvider();
        var (factory, _) = await StartAsync(logs);
        await using var _f = factory;
        using var client = factory.CreateClient();
        var id = await RegisterAsync(client);
        var token = await SignInAsync(client);
        var grants = new List<(string Role, string Outcome)>();
        var meterFactory = factory.Services.GetRequiredService<IMeterFactory>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == "Slotify.Identity" && ReferenceEquals(instrument.Meter.Scope, meterFactory)
                && instrument.Name == "slotify.identity.role_grants")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            string role = "", outcome = "";
            foreach (var tag in tags)
            {
                if (tag.Key == "role") role = (string)tag.Value!;
                if (tag.Key == "outcome") outcome = (string)tag.Value!;
            }

            lock (grants)
            {
                grants.Add((role, outcome));
            }
        });
        listener.Start();

        await PutAsync(client, "professional", token);
        await PutAsync(client, "professional", token);

        lock (grants)
        {
            Assert.Equal([("professional", "granted"), ("professional", "already_held")], grants);
        }

        var text = logs.All();
        Assert.Contains(id, text);
        Assert.Contains("professional", text);
        var lines = text.Split('\n').Where(line => line.Contains("Role professional")).ToList();
        Assert.NotEmpty(lines);
        Assert.All(lines, line => Assert.DoesNotContain("ana@example.com", line, StringComparison.OrdinalIgnoreCase));
    }
}
