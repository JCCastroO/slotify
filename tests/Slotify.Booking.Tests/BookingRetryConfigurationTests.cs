using System.Reflection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL;
using Slotify.Booking.Infrastructure.Persistence;

namespace Slotify.Booking.Tests;

public class BookingRetryConfigurationTests
{
    private const string ConnectionString = "Host=localhost;Database=unused;Username=postgres;Password=unused";

    private static void AssertRetryBudget(IExecutionStrategy strategy)
    {
        Assert.IsAssignableFrom<NpgsqlRetryingExecutionStrategy>(strategy);
        Assert.True(strategy.RetriesOnFailure);
        Assert.Equal(3, ReadMember<int>(strategy, "MaxRetryCount"));
        Assert.Equal(TimeSpan.FromSeconds(1), ReadMember<TimeSpan>(strategy, "MaxRetryDelay"));
    }

    private static T ReadMember<T>(object instance, string name)
    {
        const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        for (var type = instance.GetType(); type is not null; type = type.BaseType)
        {
            var property = type.GetProperty(name, Flags | BindingFlags.DeclaredOnly);
            if (property is not null)
            {
                return (T)property.GetValue(instance)!;
            }

            var field = type.GetField(name, Flags | BindingFlags.DeclaredOnly);
            if (field is not null)
            {
                return (T)field.GetValue(instance)!;
            }
        }

        throw new InvalidOperationException($"{name} not found on {instance.GetType()}");
    }

    [Fact]
    public void UseBookingNpgsql_builds_a_context_with_the_retrying_strategy_and_the_budget()
    {
        var builder = new DbContextOptionsBuilder<BookingDbContext>();
        builder.UseBookingNpgsql(ConnectionString);
        using var context = new BookingDbContext(builder.Options);

        AssertRetryBudget(context.Database.CreateExecutionStrategy());
    }

    [Fact]
    public async Task The_production_module_registration_resolves_a_context_with_the_same_strategy_and_budget()
    {
        await using var factory = ApiFactory.Create(Environments.Production, ConnectionString);
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<BookingDbContext>();

        AssertRetryBudget(context.Database.CreateExecutionStrategy());
    }

    [Fact]
    public void Npgsql_treats_a_serialization_failure_40001_as_transient_and_the_strategy_retries_it()
    {
        var builder = new DbContextOptionsBuilder<BookingDbContext>();
        builder.UseBookingNpgsql(ConnectionString);
        using var context = new BookingDbContext(builder.Options);
        var failure = new PostgresException("could not serialize access", "ERROR", "ERROR", PostgresErrorCodes.SerializationFailure);

        Assert.True(failure.IsTransient);
        var strategy = context.Database.CreateExecutionStrategy();
        var shouldRetryOn = strategy.GetType().GetMethod("ShouldRetryOn", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
        Assert.True((bool)shouldRetryOn.Invoke(strategy, [failure])!);
    }
}
