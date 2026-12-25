using System.Net;
using Npgsql;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class DoubleBookingRaceTests(PostgresFixture postgres)
{
    private const int Clients = 20;

    [Fact(Skip = "Fails until the exclusion constraint lands (#160); #166 removes this Skip. See https://github.com/JCCastroO/slotify/issues/166 and docs/evidence/double-booking-race-before-fix.md")]
    public async Task Parallel_clients_booking_one_slot_get_exactly_one_201_and_one_row()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var factory = ApiFactory.Create("Development", connectionString).WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RateLimiting:Register:PermitLimit", "10000");
            builder.UseSetting("RateLimiting:SignIn:PermitLimit", "10000");
        });
        using var client = factory.CreateClient();
        var owner = await CreateBookingEndpointTests.TokenAsync(client, "owner@example.com", "owner");
        var scenario = await CreateBookingEndpointTests.SeedAsync(client, owner);
        var tokens = new List<string>();
        for (var i = 0; i < Clients; i++)
        {
            tokens.Add(await CreateBookingEndpointTests.TokenAsync(client, $"client{i}@example.com", "client"));
        }

        var gate = new TaskCompletionSource();
        var attempts = tokens.Select(token => Task.Run(async () =>
        {
            await gate.Task;
            using var response = await CreateBookingEndpointTests.SendAsync(
                client, HttpMethod.Post, CreateBookingEndpointTests.Url(scenario.Business), token, CreateBookingEndpointTests.Body(scenario));
            return response.StatusCode;
        })).ToList();
        gate.SetResult();
        var statuses = await Task.WhenAll(attempts);

        var rows = await RowsAsync(connectionString);
        Assert.True(
            statuses.Count(s => s == HttpStatusCode.Created) == 1
            && statuses.Count(s => s == HttpStatusCode.Conflict) == Clients - 1
            && rows == 1,
            $"201s={statuses.Count(s => s == HttpStatusCode.Created)}, 409s={statuses.Count(s => s == HttpStatusCode.Conflict)}, rows={rows}");
    }

    private static async Task<long> RowsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM booking.bookings", connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }
}
