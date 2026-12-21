using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Slotify.Payments.Tests;

[Collection(PostgresCollection.Name)]
public class PaymentsMigrationTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Development_startup_applies_the_initial_migration_in_the_payments_schema()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var factory = ApiFactory.Create(Environments.Development, connectionString);
        using var client = factory.CreateClient();

        Assert.Equal(1L, await Scalar(connectionString,
            "SELECT count(*) FROM information_schema.schemata WHERE schema_name = 'payments'"));
        Assert.Equal(1L, await Scalar(connectionString,
            "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'payments' AND table_name = '__EFMigrationsHistory'"));
        Assert.Equal(1L, await Scalar(connectionString,
            "SELECT count(*) FROM payments.\"__EFMigrationsHistory\" WHERE \"MigrationId\" LIKE '%_InitialCreate'"));
    }

    private static async Task<long> Scalar(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }
}
