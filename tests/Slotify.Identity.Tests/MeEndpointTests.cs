using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Slotify.Identity.Contracts;
using Slotify.Identity.Domain;
using Slotify.Identity.Infrastructure.Persistence;

namespace Slotify.Identity.Tests;

[Collection(PostgresCollection.Name)]
public class MeEndpointTests(PostgresFixture postgres)
{
    private const string Route = "/v1/identity/me";

    private const string Password = "Tr0ub4dor&3-horse";

    private async Task<WebApplicationFactory<Program>> StartAsync() =>
        ApiFactory.Create(Environments.Development, await postgres.CreateDatabaseAsync());

    private static async Task<(string Id, string Token)> RegisterAndSignIn(HttpClient client)
    {
        var registered = await (await client.PostAsJsonAsync("/v1/identity/register", new { email = "ana@example.com", password = Password }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var signedIn = await (await client.PostAsJsonAsync("/v1/identity/sign-in", new { email = "ana@example.com", password = Password }))
            .Content.ReadFromJsonAsync<JsonElement>();
        return (registered.GetProperty("id").GetString()!, signedIn.GetProperty("accessToken").GetString()!);
    }

    [Fact]
    public async Task Register_sign_in_then_me_returns_id_email_and_roles()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var (id, token) = await RegisterAndSignIn(client);

        var response = await client.SendAsync(AuthTestHost.Get(Route, token));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(id, body.GetProperty("id").GetString());
        Assert.Equal("ana@example.com", body.GetProperty("email").GetString());
        Assert.Equal(["client"], body.GetProperty("roles").EnumerateArray().Select(role => role.GetString()));
    }

    [Fact]
    public async Task Me_shows_a_role_added_after_the_token_was_issued()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var (id, token) = await RegisterAndSignIn(client);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
            var user = (await users.GetByIdAsync(Guid.Parse(id), CancellationToken.None))!;
            user.AddRole(Role.Owner);
            await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().SaveChangesAsync();
        }

        var body = await (await client.SendAsync(AuthTestHost.Get(Route, token))).Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(["client", "owner"], body.GetProperty("roles").EnumerateArray().Select(role => role.GetString()).Order());
    }

    [Fact]
    public async Task Without_a_token_me_returns_401_with_the_unauthorized_code_and_a_challenge()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();

        var response = await client.SendAsync(AuthTestHost.Get(Route, null));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).ToString());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("unauthorized", body.GetProperty("code").GetString());
    }

    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "not-a-guid")]
    public async Task A_signed_token_without_a_usable_subject_returns_the_standard_401_and_is_counted(bool includeSubject, string subject)
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var measurements = AuthTestHost.ListenToFailedResults(factory);
        var token = AuthTestHost.Token([IdentityRoles.Client], subject: subject, includeSubject: includeSubject);

        var response = await client.SendAsync(AuthTestHost.Get(Route, token));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).ToString());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("unauthorized", body.GetProperty("code").GetString());
        Assert.Equal(401, body.GetProperty("status").GetInt32());
        lock (measurements)
        {
            Assert.Equal([(401, "unauthorized")], measurements);
        }
    }

    [Fact]
    public async Task A_valid_token_for_a_user_that_no_longer_exists_returns_404_with_the_user_code()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();

        var response = await client.SendAsync(AuthTestHost.Get(Route, AuthTestHost.Token([IdentityRoles.Client])));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("identity.not_found.user", body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Swagger_declares_the_bearer_scheme_and_only_protected_operations_require_it()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        var scheme = document.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer");
        Assert.Equal("http", scheme.GetProperty("type").GetString());
        Assert.Equal("bearer", scheme.GetProperty("scheme").GetString());
        var paths = document.GetProperty("paths");
        var me = paths.GetProperty(Route).GetProperty("get");
        Assert.Equal(["Bearer"], me.GetProperty("security").EnumerateArray().SelectMany(requirement => requirement.EnumerateObject()).Select(p => p.Name));
        foreach (var path in new[] { "/v1/identity/sign-in", "/v1/identity/register" })
        {
            Assert.False(paths.GetProperty(path).GetProperty("post").TryGetProperty("security", out _), path);
        }
    }

    [Fact]
    public async Task Current_user_is_anonymous_without_a_request()
    {
        await using var factory = await StartAsync();
        using var scope = factory.Services.CreateScope();

        var current = scope.ServiceProvider.GetRequiredService<ICurrentUser>();

        Assert.Null(current.UserId);
        Assert.Empty(current.Roles);
    }
}
