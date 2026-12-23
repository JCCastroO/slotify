using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Slotify.Identity.Infrastructure.Persistence;
using System.Diagnostics.Metrics;

namespace Slotify.Identity.Tests;

[Collection(PostgresCollection.Name)]
public class RegisterRetryRegressionTests(PostgresFixture postgres)
{
    private const string Route = "/v1/identity/register";

    private const string Password = "Tr0ub4dor&3-horse";

    private sealed class Faults
    {
        public bool FailAfterNextCommit { get; set; }

        public int CommitsAttempted { get; set; }
    }

    private sealed class CommitInterceptor(Faults faults) : DbTransactionInterceptor
    {
        public override Task TransactionCommittedAsync(
            DbTransaction transaction,
            TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            faults.CommitsAttempted++;
            if (faults.FailAfterNextCommit)
            {
                faults.FailAfterNextCommit = false;
                throw new PostgresException("could not serialize access due to concurrent update", "ERROR", "ERROR", PostgresErrorCodes.SerializationFailure);
            }

            return base.TransactionCommittedAsync(transaction, eventData, cancellationToken);
        }
    }

    private async Task<(WebApplicationFactory<Program> Factory, string ConnectionString)> StartAsync(Faults faults)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var factory = ApiFactory.Create(Environments.Development, connectionString)
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
                services.ConfigureDbContext<IdentityDbContext>(options => options.AddInterceptors(new CommitInterceptor(faults)))));
        return (factory, connectionString);
    }

    [Fact]
    public async Task Production_registration_runs_with_the_npgsql_retrying_strategy()
    {
        var (factory, _) = await StartAsync(new Faults());
        await using var disposable = factory;
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();

        Assert.Contains("NpgsqlRetryingExecutionStrategy", context.Database.CreateExecutionStrategy().GetType().Name);
    }

    [Fact]
    public async Task Commit_with_unknown_outcome_returns_201_with_the_id_of_the_single_stored_user()
    {
        var faults = new Faults();
        var (factory, connectionString) = await StartAsync(faults);
        await using var disposable = factory;
        using var client = factory.CreateClient();
        using var listener = new OutcomeListener(factory.Services.GetRequiredService<IMeterFactory>());
        var commitsBefore = faults.CommitsAttempted;
        faults.FailAfterNextCommit = true;

        var response = await client.PostAsJsonAsync(Route, new { email = "retry@example.com", password = Password });

        Assert.True(HttpStatusCode.Created == response.StatusCode, await response.Content.ReadAsStringAsync());
        var body = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
        var returnedId = body.GetProperty("id").GetGuid();
        Assert.Equal([returnedId], await ReadUserIdsAsync(connectionString));
        Assert.Equal(commitsBefore + 1, faults.CommitsAttempted);
        Assert.Equal([("success", 1L)], listener.Outcomes);
    }

    [Fact]
    public async Task Real_duplicate_returns_409_email_taken_and_is_counted_once()
    {
        var faults = new Faults();
        var (factory, connectionString) = await StartAsync(faults);
        await using var disposable = factory;
        using var client = factory.CreateClient();
        await client.PostAsJsonAsync(Route, new { email = "dup@example.com", password = Password });
        using var listener = new OutcomeListener(factory.Services.GetRequiredService<IMeterFactory>());
        var commitsBefore = faults.CommitsAttempted;

        var response = await client.PostAsJsonAsync(Route, new { email = "DUP@example.com", password = Password });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("email_taken", await response.Content.ReadAsStringAsync());
        Assert.Single(await ReadUserIdsAsync(connectionString));
        Assert.Equal(commitsBefore, faults.CommitsAttempted);
        Assert.Equal([("duplicate", 1L)], listener.Outcomes);
    }

    private static async Task<List<Guid>> ReadUserIdsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT id FROM identity.users", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var ids = new List<Guid>();
        while (await reader.ReadAsync())
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }
}
