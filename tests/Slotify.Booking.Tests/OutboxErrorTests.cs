using Microsoft.EntityFrameworkCore;
using Npgsql;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;

namespace Slotify.Booking.Tests;

public class OutboxErrorTests
{
    private const string Secret = "ana@example.com password=hunter2";

    private static PostgresException Postgres() =>
        new(Secret, "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation, detail: $"Key (email)=({Secret}) already exists.");

    [Fact]
    public void Only_the_exception_type_is_kept()
    {
        var error = OutboxError.Describe(new InvalidOperationException(Secret, new ArgumentException(Secret)));

        Assert.Equal("System.InvalidOperationException", error);
    }

    [Fact]
    public void A_postgres_exception_keeps_its_type_and_sql_state()
    {
        Assert.Equal("Npgsql.PostgresException (SqlState 23505)", OutboxError.Describe(Postgres()));
    }

    [Fact]
    public void A_wrapped_postgres_exception_keeps_the_outer_type_and_the_inner_sql_state()
    {
        var wrapped = new DbUpdateException(Secret, new InvalidOperationException(Secret, Postgres()));

        Assert.Equal("Microsoft.EntityFrameworkCore.DbUpdateException (SqlState 23505)", OutboxError.Describe(wrapped));
    }

    [Fact]
    public void A_database_exception_without_a_sql_state_keeps_only_the_type()
    {
        Assert.Equal("Npgsql.NpgsqlException", OutboxError.Describe(new NpgsqlException(Secret)));
    }

    [Fact]
    public void A_very_long_type_name_is_cut_to_500_characters()
    {
        var exception = new GenericException<Dictionary<Dictionary<string, List<Guid>>, Dictionary<string, List<Guid>>>>(Secret);

        var error = OutboxError.Describe(exception);

        Assert.True(exception.GetType().FullName!.Length > 500);
        Assert.Equal(500, error.Length);
        Assert.DoesNotContain("hunter2", error);
    }

    private sealed class GenericException<T>(string message) : Exception(message);
}
