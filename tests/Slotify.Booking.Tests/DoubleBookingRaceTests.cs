using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Slotify.Booking.Domain;
using Slotify.Booking.Infrastructure.Persistence;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class DoubleBookingRaceTests(PostgresFixture postgres)
{
    private const int Clients = 100;
    private const int PoolSize = 100;

    private sealed record Setup(
        WebApplicationFactory<Program> Factory,
        HttpClient Client,
        CreateBookingEndpointTests.Scenario Scenario,
        List<string> Tokens,
        string ConnectionString) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Factory.DisposeAsync();
        }
    }

    private async Task<Setup> PrepareAsync(int clients, Func<string, Task>? beforeRace = null, bool bypassFastPath = false)
    {
        var connectionString = new NpgsqlConnectionStringBuilder(await postgres.CreateDatabaseAsync())
        {
            MaxPoolSize = PoolSize,
        }.ConnectionString;
        await AssertPoolIsBelowMaxConnectionsAsync(connectionString);
        var factory = ApiFactory.Create("Development", connectionString).WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RateLimiting:Register:PermitLimit", "10000");
            builder.UseSetting("RateLimiting:SignIn:PermitLimit", "10000");
            if (bypassFastPath)
            {
                // Only for the mutation test: the fast-path overlap check is timing dependent, so skip it and let
                // the (still real) advisory lock serialize the inserts. Nothing but the constraint can then reject.
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IReservationRepository>();
                    services.AddScoped<IReservationRepository>(provider =>
                        new BookingExclusionConstraintTests.NoFastPathRepository(
                            new ReservationRepository(provider.GetRequiredService<BookingDbContext>()),
                            keepLock: true));
                });
            }
        });
        var client = factory.CreateClient();
        var owner = await CreateBookingEndpointTests.TokenAsync(client, "owner@example.com", "owner");
        var scenario = await CreateBookingEndpointTests.SeedAsync(client, owner);
        var tokens = new List<string>();
        for (var i = 0; i < clients; i++)
        {
            tokens.Add(await CreateBookingEndpointTests.TokenAsync(client, $"client{i}@example.com", "client"));
        }

        if (beforeRace is not null)
        {
            await beforeRace(connectionString);
        }

        return new Setup(factory, client, scenario, tokens, connectionString);
    }

    private static async Task AssertPoolIsBelowMaxConnectionsAsync(string connectionString)
    {
        var maxConnections = int.Parse((string)(await ScalarAsync(connectionString, "SHOW max_connections"))!);
        var poolSize = new NpgsqlConnectionStringBuilder(connectionString).MaxPoolSize;
        Assert.True(poolSize < maxConnections, $"Maximum Pool Size {poolSize} must stay below max_connections {maxConnections}");
    }

    private static async Task<(HttpStatusCode Status, Guid Id)> BookWithIdAsync(HttpClient client, CreateBookingEndpointTests.Scenario scenario, string token, string key, string? startsAt = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, CreateBookingEndpointTests.Url(scenario.Business));
        request.Headers.Add("Idempotency-Key", key);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = JsonContent.Create(CreateBookingEndpointTests.Body(scenario, startsAt));
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, TryReadId(text));
    }

    private static Guid TryReadId(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Guid.Empty;
        }

        try
        {
            using var body = JsonDocument.Parse(text);
            return body.RootElement.ValueKind == JsonValueKind.Object
                && body.RootElement.TryGetProperty("id", out var id)
                && id.TryGetGuid(out var guid)
                ? guid
                : Guid.Empty;
        }
        catch (JsonException)
        {
            return Guid.Empty;
        }
    }

    private static async Task<HttpStatusCode> BookAsync(HttpClient client, CreateBookingEndpointTests.Scenario scenario, string token, string? key = null, string? startsAt = null) =>
        (await BookWithIdAsync(client, scenario, token, key ?? Guid.NewGuid().ToString(), startsAt)).Status;

    private static async Task<T[]> RaceAsync<T>(IEnumerable<Func<Task<T>>> attempts)
    {
        var gate = new TaskCompletionSource();
        var running = attempts.Select(attempt => Task.Run(async () =>
        {
            await gate.Task;
            return await attempt();
        })).ToList();
        gate.SetResult();
        return await Task.WhenAll(running);
    }

    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    private static async Task<long> RowsAsync(string connectionString) =>
        (long)(await ScalarAsync(connectionString, "SELECT count(*) FROM booking.bookings"))!;

    private static Task DropExclusionConstraintAsync(string connectionString) =>
        ScalarAsync(connectionString, "ALTER TABLE booking.bookings DROP CONSTRAINT ex_bookings_no_overlap");

    private async Task<(HttpStatusCode[] Statuses, long Rows)> RunSameSlotRaceAsync(Func<string, Task>? beforeRace = null, bool bypassFastPath = false)
    {
        await using var setup = await PrepareAsync(Clients, beforeRace, bypassFastPath);
        var statuses = await RaceAsync(setup.Tokens.Select(token =>
            (Func<Task<HttpStatusCode>>)(() => BookAsync(setup.Client, setup.Scenario, token))));
        return (statuses, await RowsAsync(setup.ConnectionString));
    }

    [Fact]
    public async Task Parallel_clients_booking_one_slot_get_exactly_one_201_and_one_row()
    {
        var (statuses, rows) = await RunSameSlotRaceAsync();

        Assert.True(
            statuses.Count(s => s == HttpStatusCode.Created) == 1
            && statuses.Count(s => s == HttpStatusCode.Conflict) == Clients - 1
            && rows == 1,
            $"201s={statuses.Count(s => s == HttpStatusCode.Created)}, 409s={statuses.Count(s => s == HttpStatusCode.Conflict)}, rows={rows}");
        Assert.DoesNotContain(statuses, s => (int)s >= 500);
    }

    [Fact]
    public async Task Without_the_exclusion_constraint_the_race_double_books_which_proves_the_race_test_works()
    {
        var (statuses, rows) = await RunSameSlotRaceAsync(DropExclusionConstraintAsync, bypassFastPath: true);

        Assert.True(rows > 1, $"expected a double booking without the constraint, rows={rows}");
        Assert.True(statuses.Count(s => s == HttpStatusCode.Created) > 1);
    }

    [Fact]
    public async Task Twenty_requests_with_one_key_all_return_201_with_the_same_booking_and_one_row()
    {
        await using var setup = await PrepareAsync(1);
        var token = setup.Tokens[0];
        var key = Guid.NewGuid().ToString();

        var responses = await RaceAsync(Enumerable.Range(0, 20).Select(_ =>
            (Func<Task<(HttpStatusCode Status, Guid Id)>>)(() => BookWithIdAsync(setup.Client, setup.Scenario, token, key))));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.Status));
        Assert.Single(responses.Select(response => response.Id).Distinct());
        Assert.Equal(1L, await RowsAsync(setup.ConnectionString));
    }

    [Fact]
    public async Task Overlapping_bookings_with_different_start_times_leave_one_booking()
    {
        const int perStart = 5;
        string[] times = ["09:00", "09:15", "09:30", "09:45"];
        await using var setup = await PrepareAsync(times.Length * perStart);

        var statuses = await RaceAsync(setup.Tokens.Select((token, index) =>
            (Func<Task<HttpStatusCode>>)(() => BookAsync(setup.Client, setup.Scenario, token, Guid.NewGuid().ToString(), CreateBookingEndpointTests.StartsAt(times[index % times.Length])))));

        var summary = string.Join(", ", statuses.GroupBy(s => s).Select(g => $"{(int)g.Key}x{g.Count()}"));
        Assert.True(statuses.Count(s => s == HttpStatusCode.Created) == 1, summary);
        Assert.True(statuses.Count(s => s == HttpStatusCode.Conflict) == statuses.Length - 1, summary);
        Assert.Equal(1L, await RowsAsync(setup.ConnectionString));
    }
}
