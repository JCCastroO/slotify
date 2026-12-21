using System.Net;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class BookingMigrationTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Development_startup_applies_the_initial_migration_in_the_booking_schema()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var factory = ApiFactory.Create(Environments.Development, connectionString);
        using var client = factory.CreateClient();

        Assert.Equal(1L, await Scalar(connectionString,
            "SELECT count(*) FROM information_schema.schemata WHERE schema_name = 'booking'"));
        Assert.Equal(1L, await Scalar(connectionString,
            "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'booking' AND table_name = '__EFMigrationsHistory'"));
        Assert.Equal(1L, await Scalar(connectionString,
            "SELECT count(*) FROM booking.\"__EFMigrationsHistory\" WHERE \"MigrationId\" LIKE '%_InitialCreate'"));
        Assert.Equal(0L, await Scalar(connectionString,
            "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public'"));
    }

    [Fact]
    public async Task Development_startup_migrates_all_five_modules_and_leaves_public_empty()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var factory = ApiFactory.Create(Environments.Development, connectionString);
        using var client = factory.CreateClient();

        foreach (var schema in new[] { "booking", "catalog", "payments", "notifications", "identity" })
        {
            Assert.Equal(1L, await Scalar(connectionString,
                $"SELECT count(*) FROM information_schema.tables WHERE table_schema = '{schema}' AND table_name = '__EFMigrationsHistory'"));
        }

        Assert.Equal(0L, await Scalar(connectionString,
            "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public'"));
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task Other_environments_apply_no_migration(string environment)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var factory = ApiFactory.Create(environment, connectionString);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/weatherforecast");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0L, await Scalar(connectionString,
            "SELECT count(*) FROM information_schema.schemata WHERE schema_name = 'booking'"));
    }

    private static async Task<long> Scalar(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }
}
