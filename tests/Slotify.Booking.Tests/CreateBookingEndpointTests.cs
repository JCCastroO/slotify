using System.Net;
using System.Security.Claims;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class CreateBookingEndpointTests(PostgresFixture postgres)
{
    private const string Password = "Tr0ub4dor&3-horse";

    private static readonly string[] Days = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];

    internal static string FutureDate => DateTime.UtcNow.AddDays(3).ToString("yyyy-MM-dd");

    internal static string StartsAt(string time = "09:00") => $"{FutureDate}T{time}:00-03:00";

    private async Task<WebApplicationFactory<Program>> StartAsync() =>
        ApiFactory.Create("Development", await postgres.CreateDatabaseAsync());

    internal static async Task<string> SignInAsync(HttpClient client, string email) =>
        (await (await client.PostAsJsonAsync("/v1/identity/sign-in", new { email, password = Password }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

    internal static async Task<string> TokenAsync(HttpClient client, string email, string? role)
    {
        await client.PostAsJsonAsync("/v1/identity/register", new { email, password = Password });
        var token = await SignInAsync(client, email);
        if (role is not null)
        {
            var grant = await SendAsync(client, HttpMethod.Put, $"/v1/identity/me/roles/{role}", token);
            Assert.Equal(HttpStatusCode.OK, grant.StatusCode);
            token = await SignInAsync(client, email);
        }

        return token;
    }

    internal static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, string? token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (method == HttpMethod.Post && url.EndsWith("/bookings", StringComparison.Ordinal))
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await client.SendAsync(request);
    }

    internal static async Task<Guid> CreateAsync(HttpClient client, string token, string url, object body)
    {
        var response = await SendAsync(client, HttpMethod.Post, url, token, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    internal sealed record Scenario(Guid Business, Guid Service, Guid Professional);

    internal static async Task<Scenario> SeedAsync(HttpClient client, string owner, int priceInCents = 5000)
    {
        var business = await CreateAsync(client, owner, "/v1/catalog/businesses", new { name = "Acme", timeZone = "America/Sao_Paulo" });
        var root = $"/v1/catalog/businesses/{business}";
        var service = await CreateAsync(client, owner, $"{root}/services", new { name = "Cut", durationMinutes = 60, priceInCents });
        var professional = await CreateAsync(client, owner, $"{root}/professionals", new { name = "Maria" });
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(client, HttpMethod.Put, $"{root}/professionals/{professional}/services/{service}", owner)).StatusCode);
        var hours = new { days = Days.Select(day => new { day, intervals = new[] { new { start = "09:00", end = "11:00" } } }) };
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Put, $"{root}/professionals/{professional}/working-hours", owner, hours)).StatusCode);
        return new Scenario(business, service, professional);
    }

    internal static string Url(Guid business) => $"/v1/booking/businesses/{business}/bookings";

    internal static object Body(Scenario scenario, string? startsAt = null) =>
        new { serviceId = scenario.Service, professionalId = scenario.Professional, startsAt = startsAt ?? StartsAt() };

    private static async Task<string> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;

    private static async Task<Guid> MeAsync(HttpClient client, string token) =>
        (await (await SendAsync(client, HttpMethod.Get, "/v1/identity/me", token)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

    [Fact]
    public async Task Returns_201_with_the_booking_and_a_location_to_the_get_by_id_route()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var clientToken = await TokenAsync(client, "bruno@example.com", "client");

        var response = await SendAsync(client, HttpMethod.Post, Url(scenario.Business), clientToken, Body(scenario));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var id = body.GetProperty("id").GetGuid();
        Assert.Equal($"/v1/booking/bookings/{id}", response.Headers.Location?.OriginalString);
        Assert.Equal(scenario.Business, body.GetProperty("businessId").GetGuid());
        Assert.Equal(scenario.Service, body.GetProperty("serviceId").GetGuid());
        Assert.Equal(scenario.Professional, body.GetProperty("professionalId").GetGuid());
        Assert.Equal("pending", body.GetProperty("status").GetString());
        Assert.True(body.GetProperty("expiresAt").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddMinutes(14));
        Assert.True(body.GetProperty("expiresAt").GetDateTimeOffset() <= DateTimeOffset.UtcNow.AddMinutes(15));
        Assert.Equal("Cut", body.GetProperty("serviceName").GetString());
        Assert.Equal(60, body.GetProperty("durationMinutes").GetInt32());
        Assert.Equal(5000, body.GetProperty("priceInCents").GetInt32());
        Assert.Equal(DateTimeOffset.Parse(StartsAt()), body.GetProperty("startsAt").GetDateTimeOffset());
        Assert.Equal(DateTimeOffset.Parse(StartsAt()).AddHours(1), body.GetProperty("endsAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task A_free_service_returns_201_confirmed_with_a_null_expires_at()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner, 0);
        var clientToken = await TokenAsync(client, "bruno@example.com", "client");

        var response = await SendAsync(client, HttpMethod.Post, Url(scenario.Business), clientToken, Body(scenario));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("confirmed", body.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("expiresAt").ValueKind);
    }

    [Fact]
    public async Task A_client_id_in_the_body_is_ignored_and_the_token_user_is_used()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var clientToken = await TokenAsync(client, "bruno@example.com", "client");
        var other = await MeAsync(client, owner);
        var me = await MeAsync(client, clientToken);

        var response = await SendAsync(
            client,
            HttpMethod.Post,
            Url(scenario.Business),
            clientToken,
            new { serviceId = scenario.Service, professionalId = scenario.Professional, startsAt = StartsAt(), clientId = other });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(me, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("clientId").GetGuid());
    }

    [Fact]
    public async Task Without_a_token_returns_401()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();

        var response = await SendAsync(client, HttpMethod.Post, Url(Guid.NewGuid()), null, new { serviceId = Guid.NewGuid(), professionalId = Guid.NewGuid(), startsAt = StartsAt() });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("professional")]
    [InlineData("owner")]
    [InlineData("professional", "owner")]
    public async Task A_user_without_the_client_role_gets_403(params string[] roles)
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([new Claim("sub", Guid.NewGuid().ToString()), .. roles.Select(role => new Claim("role", role))]),
            Issuer = "slotify",
            Audience = "slotify-api",
            Expires = DateTime.UtcNow.AddMinutes(30),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(ApiFactory.TestSigningKey)), SecurityAlgorithms.HmacSha256),
        });

        var response = await SendAsync(client, HttpMethod.Post, Url(scenario.Business), token, Body(scenario));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("tomorrow")]
    [InlineData("2030-05-06T09:00:00")]
    [InlineData("")]
    [InlineData(null)]
    public async Task An_invalid_starts_at_returns_400_problem(string? startsAt)
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var token = await TokenAsync(client, "bruno@example.com", "client");

        var response = await SendAsync(client, HttpMethod.Post, Url(scenario.Business), token, new { serviceId = scenario.Service, professionalId = scenario.Professional, startsAt });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("booking.validation.invalid_starts_at", await CodeAsync(response));
    }

    public static TheoryData<string, string[]> InvalidKeys => new()
    {
        { "missing", [] },
        { "empty", [""] },
        { "101 characters", [new string('a', 101)] },
        { "space", ["has space"] },
        { "control character", ["tab\tkey"] },
        { "non-ASCII", ["caf\u00e9"] },
        { "two headers", ["first", "second"] },
        { "comma joined", ["first,second", "third"] },
    };

    [Theory]
    [MemberData(nameof(InvalidKeys))]
    public async Task An_invalid_idempotency_key_returns_400_idempotency_key_required(string description, string[] keys)
    {
        Assert.NotEmpty(description);
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var token = await TokenAsync(client, "bruno@example.com", "client");
        using var request = new HttpRequestMessage(HttpMethod.Post, Url(scenario.Business)) { Content = JsonContent.Create(Body(scenario)) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        foreach (var key in keys)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        }

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("booking.validation.idempotency_key_required", await CodeAsync(response));
    }

    [Fact]
    public async Task A_key_of_100_visible_ascii_characters_is_accepted()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var token = await TokenAsync(client, "bruno@example.com", "client");
        using var request = new HttpRequestMessage(HttpMethod.Post, Url(scenario.Business)) { Content = JsonContent.Create(Body(scenario)) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("Idempotency-Key", new string('~', 100));

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Missing_ids_return_400_invalid_request()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var token = await TokenAsync(client, "bruno@example.com", "client");

        var response = await SendAsync(client, HttpMethod.Post, Url(scenario.Business), token, new { startsAt = StartsAt() });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("booking.validation.invalid_request", await CodeAsync(response));
    }

    [Fact]
    public async Task A_malformed_business_id_or_body_returns_400()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var token = await TokenAsync(client, "bruno@example.com", "client");

        var badId = await SendAsync(client, HttpMethod.Post, "/v1/booking/businesses/not-a-guid/bookings", token, new { startsAt = StartsAt() });
        using var badJson = new HttpRequestMessage(HttpMethod.Post, Url(Guid.NewGuid())) { Content = new StringContent("{", Encoding.UTF8, "application/json") };
        badJson.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var badBody = await client.SendAsync(badJson);

        Assert.Equal(HttpStatusCode.BadRequest, badId.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badBody.StatusCode);
    }

    [Fact]
    public async Task An_unknown_business_service_or_professional_returns_404()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var token = await TokenAsync(client, "bruno@example.com", "client");

        var business = await SendAsync(client, HttpMethod.Post, Url(Guid.NewGuid()), token, Body(scenario));
        var service = await SendAsync(client, HttpMethod.Post, Url(scenario.Business), token, Body(scenario with { Service = Guid.NewGuid() }));
        var professional = await SendAsync(client, HttpMethod.Post, Url(scenario.Business), token, Body(scenario with { Professional = Guid.NewGuid() }));

        Assert.Equal(HttpStatusCode.NotFound, business.StatusCode);
        Assert.Equal("booking.not_found.business", await CodeAsync(business));
        Assert.Equal(HttpStatusCode.NotFound, service.StatusCode);
        Assert.Equal("booking.not_found.service", await CodeAsync(service));
        Assert.Equal(HttpStatusCode.NotFound, professional.StatusCode);
        Assert.Equal("booking.not_found.professional", await CodeAsync(professional));
    }

    [Fact]
    public async Task A_booked_slot_returns_409_slot_taken_and_back_to_back_returns_201()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var first = await TokenAsync(client, "bruno@example.com", "client");
        var second = await TokenAsync(client, "carla@example.com", "client");
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(client, HttpMethod.Post, Url(scenario.Business), first, Body(scenario))).StatusCode);

        var taken = await SendAsync(client, HttpMethod.Post, Url(scenario.Business), second, Body(scenario));
        var overlapping = await SendAsync(client, HttpMethod.Post, Url(scenario.Business), second, Body(scenario, StartsAt("09:30")));
        var adjacent = await SendAsync(client, HttpMethod.Post, Url(scenario.Business), second, Body(scenario, StartsAt("10:00")));

        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        Assert.Equal("booking.conflict.slot_taken", await CodeAsync(taken));
        Assert.Equal(HttpStatusCode.Conflict, overlapping.StatusCode);
        Assert.Equal(HttpStatusCode.Created, adjacent.StatusCode);
    }

    [Fact]
    public async Task An_inactive_service_returns_409_item_inactive()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var token = await TokenAsync(client, "bruno@example.com", "client");
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(client, HttpMethod.Post, $"/v1/catalog/businesses/{scenario.Business}/services/{scenario.Service}/deactivate", owner)).StatusCode);

        var response = await SendAsync(client, HttpMethod.Post, Url(scenario.Business), token, Body(scenario));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("booking.conflict.item_inactive", await CodeAsync(response));
    }

    [Fact]
    public async Task A_time_that_is_not_offered_returns_422_slot_not_offered()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var token = await TokenAsync(client, "bruno@example.com", "client");

        var response = await SendAsync(client, HttpMethod.Post, Url(scenario.Business), token, Body(scenario, StartsAt("07:00")));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("booking.business.slot_not_offered", await CodeAsync(response));
    }

    [Fact]
    public async Task A_professional_who_does_not_offer_the_service_returns_422_service_not_offered()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var token = await TokenAsync(client, "bruno@example.com", "client");
        var other = await CreateAsync(client, owner, $"/v1/catalog/businesses/{scenario.Business}/professionals", new { name = "Joao" });

        var response = await SendAsync(client, HttpMethod.Post, Url(scenario.Business), token, Body(scenario with { Professional = other }));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("booking.business.service_not_offered", await CodeAsync(response));
    }

    [Fact]
    public async Task A_booked_slot_disappears_from_the_slots_list()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var token = await TokenAsync(client, "bruno@example.com", "client");
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(client, HttpMethod.Post, Url(scenario.Business), token, Body(scenario))).StatusCode);

        var slots = await SendAsync(client, HttpMethod.Get, $"/v1/booking/businesses/{scenario.Business}/services/{scenario.Service}/slots?date={FutureDate}", token);

        var starts = (await slots.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("slots").EnumerateArray().Select(s => s.GetProperty("startsAt").GetString()).ToList();
        Assert.DoesNotContain(StartsAt(), starts);
    }

    [Fact]
    public async Task Swagger_documents_the_route_with_the_error_codes()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        var operation = document.GetProperty("paths").GetProperty("/v1/booking/businesses/{businessId}/bookings").GetProperty("post");
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "201", "400", "401", "403", "404", "409", "422", "500" })
        {
            Assert.True(responses.TryGetProperty(status, out _), status);
        }

        Assert.Equal(["Bearer"], operation.GetProperty("security").EnumerateArray().SelectMany(r => r.EnumerateObject()).Select(p => p.Name));
        Assert.True(operation.TryGetProperty("requestBody", out _));
        var header = operation.GetProperty("parameters").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "Idempotency-Key");
        Assert.Equal("header", header.GetProperty("in").GetString());
        Assert.True(header.GetProperty("required").GetBoolean());
        Assert.Equal(1, header.GetProperty("schema").GetProperty("minLength").GetInt32());
        Assert.Equal(100, header.GetProperty("schema").GetProperty("maxLength").GetInt32());
        var description = operation.GetProperty("description").GetString();
        foreach (var code in new[] { "booking.validation.idempotency_key_required", "booking.conflict.idempotency_key_reused", "booking.validation.invalid_starts_at", "booking.validation.invalid_request", "booking.not_found.business", "booking.not_found.service", "booking.not_found.professional", "booking.conflict.item_inactive", "booking.conflict.slot_taken", "booking.business.slot_not_offered", "booking.business.service_not_offered", "booking.business.unknown_time_zone" })
        {
            Assert.Contains(code, description);
        }
    }
}
