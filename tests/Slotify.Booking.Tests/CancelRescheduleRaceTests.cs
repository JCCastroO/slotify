using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using static Slotify.Booking.Tests.CreateBookingEndpointTests;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class CancelRescheduleRaceTests(PostgresFixture postgres)
{
    private const int Iterations = 10;

    private sealed record Row(DateTimeOffset StartsAt, string Status, DateTimeOffset? CancelledAt, Guid? CancelledBy);

    private static string At(int daysAhead, string time) =>
        $"{DateTime.UtcNow.AddDays(daysAhead):yyyy-MM-dd}T{time}:00-03:00";

    private static string RescheduleUrl(Guid id) => $"/v1/booking/bookings/{id}/reschedule";

    private static string CancelUrl(Guid id) => $"/v1/booking/bookings/{id}/cancel";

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

    private static async Task<(HttpStatusCode Status, string? Code)> RescheduleAsync(HttpClient client, string token, Guid id, string startsAt)
    {
        using var response = await SendAsync(client, HttpMethod.Post, RescheduleUrl(id), token, new { startsAt });
        return (response.StatusCode, await CodeOrNullAsync(response));
    }

    private static async Task<(HttpStatusCode Status, string? Code)> CancelAsync(HttpClient client, string token, Guid id)
    {
        using var response = await SendAsync(client, HttpMethod.Post, CancelUrl(id), token);
        return (response.StatusCode, await CodeOrNullAsync(response));
    }

    private static async Task<string?> CodeOrNullAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        using var body = JsonDocument.Parse(text);
        return body.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private static async Task<Row> ReadAsync(string connectionString, Guid id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT starts_at, status, cancelled_at, cancelled_by FROM booking.bookings WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return new Row(
            new DateTimeOffset(reader.GetDateTime(0), TimeSpan.Zero),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : new DateTimeOffset(reader.GetDateTime(2), TimeSpan.Zero),
            reader.IsDBNull(3) ? null : reader.GetGuid(3));
    }

    [Fact]
    public async Task Two_bookings_racing_to_one_free_slot_get_one_200_and_one_409_and_the_loser_keeps_its_slot()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var factory = ApiFactory.Create("Development", connectionString);
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "owner@example.com", "owner");
        var scenario = await SeedAsync(client, owner, 0);
        var tokenA = await TokenAsync(client, "a@example.com", "client");
        var tokenB = await TokenAsync(client, "b@example.com", "client");

        for (var i = 0; i < Iterations; i++)
        {
            var day = 3 + 3 * i;
            var originalA = At(day, "09:00");
            var originalB = At(day + 1, "09:00");
            var target = At(day + 2, "10:00");
            var a = await CreateAsync(client, tokenA, Url(scenario.Business), Body(scenario, originalA));
            var b = await CreateAsync(client, tokenB, Url(scenario.Business), Body(scenario, originalB));

            var results = await RaceAsync(new[]
            {
                (Func<Task<(HttpStatusCode Status, string? Code)>>)(() => RescheduleAsync(client, tokenA, a, target)),
                () => RescheduleAsync(client, tokenB, b, target),
            });

            var summary = $"iteration {i}: {string.Join(", ", results.Select(r => $"{(int)r.Status}/{r.Code}"))}";
            Assert.True(results.Count(r => r.Status == HttpStatusCode.OK) == 1, summary);
            var loser = results.Single(r => r.Status != HttpStatusCode.OK);
            Assert.True(loser.Status == HttpStatusCode.Conflict && loser.Code == "booking.conflict.slot_taken", summary);

            var rowA = await ReadAsync(connectionString, a);
            var rowB = await ReadAsync(connectionString, b);
            var targetTime = DateTimeOffset.Parse(target);
            var winnerIsA = results[0].Status == HttpStatusCode.OK;
            Assert.Equal(1, new[] { rowA, rowB }.Count(r => r.StartsAt == targetTime));
            Assert.Equal(winnerIsA ? targetTime : DateTimeOffset.Parse(originalA), rowA.StartsAt);
            Assert.Equal(winnerIsA ? DateTimeOffset.Parse(originalB) : targetTime, rowB.StartsAt);
            Assert.All(new[] { rowA, rowB }, r => Assert.Equal("confirmed", r.Status));
        }
    }

    [Fact]
    public async Task A_cancel_racing_a_reschedule_of_one_booking_ends_in_a_consistent_state()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var factory = ApiFactory.Create("Development", connectionString);
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "owner@example.com", "owner");
        var scenario = await SeedAsync(client, owner, 0);
        var token = await TokenAsync(client, "a@example.com", "client");

        for (var i = 0; i < Iterations; i++)
        {
            var day = 3 + 2 * i;
            var original = DateTimeOffset.Parse(At(day, "09:00"));
            var target = DateTimeOffset.Parse(At(day, "10:00"));
            var id = await CreateAsync(client, token, Url(scenario.Business), Body(scenario, At(day, "09:00")));

            var results = await RaceAsync(new[]
            {
                (Func<Task<(HttpStatusCode Status, string? Code)>>)(() => CancelAsync(client, token, id)),
                () => RescheduleAsync(client, token, id, At(day, "10:00")),
            });
            var cancel = results[0];
            var reschedule = results[1];
            var summary = $"iteration {i}: cancel {(int)cancel.Status}/{cancel.Code}, reschedule {(int)reschedule.Status}/{reschedule.Code}";

            Assert.True(cancel.Status == HttpStatusCode.NoContent, summary);
            var row = await ReadAsync(connectionString, id);
            Assert.True(row.Status == "cancelled" && row.CancelledAt is not null && row.CancelledBy is not null, summary);

            if (reschedule.Status == HttpStatusCode.OK)
            {
                Assert.True(row.StartsAt == target, $"{summary}; cancelled row must carry the new time");
            }
            else
            {
                Assert.True(
                    reschedule.Status == HttpStatusCode.Conflict && reschedule.Code == "booking.conflict.booking_not_active",
                    summary);
                Assert.True(row.StartsAt == original, $"{summary}; cancel won, the time must stay the original");
            }
        }
    }
}
