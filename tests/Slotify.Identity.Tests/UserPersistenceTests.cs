using Microsoft.EntityFrameworkCore;
using Npgsql;
using Slotify.Identity.Application;
using Slotify.Identity.Domain;
using Slotify.Identity.Infrastructure.Persistence;

namespace Slotify.Identity.Tests;

[Collection(PostgresCollection.Name)]
public class UserPersistenceTests(PostgresFixture postgres)
{
    private static Email AnEmail(string value = "ana@example.com") =>
        Email.Create(value).TryGetValue(out var email) ? email : throw new InvalidOperationException();

    private static IdentityDbContext NewContext(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<IdentityDbContext>();
        builder.UseIdentityNpgsql(connectionString);
        return new IdentityDbContext(builder.Options);
    }

    private async Task<string> MigratedDatabaseAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        return connectionString;
    }

    private static async Task<Guid> SeedUserAsync(string connectionString, string email = "ana@example.com")
    {
        await using var context = NewContext(connectionString);
        var user = User.Register(AnEmail(email), "hash");
        new UserRepository(context).Add(user);
        Assert.True((await ((IIdentityUnitOfWork)context).SaveChangesAsync(default)).IsSuccess);
        return user.Id;
    }

    [Fact]
    public async Task Migration_creates_the_identity_tables_and_nothing_in_public()
    {
        var connectionString = await MigratedDatabaseAsync();

        Assert.Equal(2L, await Scalar(connectionString,
            "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'identity' AND table_name IN ('users', 'user_roles')"));
        Assert.Equal(1L, await Scalar(connectionString,
            "SELECT count(*) FROM pg_indexes WHERE schemaname = 'identity' AND indexname = 'ux_users_email' AND indexdef LIKE 'CREATE UNIQUE%'"));
        Assert.Equal("user_id,role", await Text(connectionString,
            "SELECT string_agg(a.attname, ',' ORDER BY k.ord) FROM pg_constraint c " +
            "CROSS JOIN LATERAL unnest(c.conkey) WITH ORDINALITY AS k(attnum, ord) " +
            "JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = k.attnum " +
            "WHERE c.conrelid = 'identity.user_roles'::regclass AND c.contype = 'p'"));
        Assert.Equal(1L, await Scalar(connectionString,
            "SELECT count(*) FROM pg_constraint WHERE conrelid = 'identity.user_roles'::regclass AND contype = 'c'"));
        Assert.Equal(0L, await Scalar(connectionString,
            "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public'"));
    }

    [Fact]
    public async Task Check_constraint_rejects_an_unknown_role()
    {
        var connectionString = await MigratedDatabaseAsync();
        var id = await SeedUserAsync(connectionString);
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("INSERT INTO identity.user_roles (user_id, role) VALUES (@id, 'admin')", connection);
        command.Parameters.AddWithValue("id", id);

        var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());

        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
    }

    [Fact]
    public async Task A_user_with_two_roles_is_saved_and_reloaded()
    {
        var connectionString = await MigratedDatabaseAsync();
        Guid id;
        await using (var context = NewContext(connectionString))
        {
            var user = User.Register(AnEmail("  Ana@Example.com "), "opaque-hash");
            user.AddRole(Role.Owner);
            id = user.Id;
            new UserRepository(context).Add(user);

            var result = await ((IIdentityUnitOfWork)context).SaveChangesAsync(default);

            Assert.True(result.IsSuccess);
        }

        await using var reading = NewContext(connectionString);
        var reloaded = await new UserRepository(reading).GetByIdAsync(id, default);

        Assert.NotNull(reloaded);
        Assert.Equal("ana@example.com", reloaded.Email.Value);
        Assert.Equal("opaque-hash", reloaded.PasswordHash);
        Assert.Equal([Role.Client, Role.Owner], reloaded.Roles.OrderBy(role => role.Value));
        Assert.NotNull(await new UserRepository(reading).GetByEmailAsync(AnEmail(), default));
    }

    [Fact]
    public async Task A_role_added_to_a_loaded_user_is_saved()
    {
        var connectionString = await MigratedDatabaseAsync();
        var id = await SeedUserAsync(connectionString);
        await using (var context = NewContext(connectionString))
        {
            var user = await new UserRepository(context).GetByIdAsync(id, default);
            user!.AddRole(Role.Professional);
            Assert.True((await ((IIdentityUnitOfWork)context).SaveChangesAsync(default)).IsSuccess);
        }

        await using var reading = NewContext(connectionString);
        var reloaded = await new UserRepository(reading).GetByIdAsync(id, default);
        Assert.Equal(["client", "professional"], reloaded!.Roles.Select(role => role.Value).Order());
    }

    [Fact]
    public async Task The_repository_never_saves()
    {
        var connectionString = await MigratedDatabaseAsync();
        await using (var context = NewContext(connectionString))
        {
            new UserRepository(context).Add(User.Register(AnEmail(), "hash"));
        }

        Assert.Equal(0L, await Scalar(connectionString, "SELECT count(*) FROM identity.users"));
    }

    [Fact]
    public async Task A_duplicate_email_returns_email_taken()
    {
        var connectionString = await MigratedDatabaseAsync();
        await SeedUserAsync(connectionString);
        await using var context = NewContext(connectionString);
        new UserRepository(context).Add(User.Register(AnEmail(" ANA@example.com"), "other"));

        var result = await ((IIdentityUnitOfWork)context).SaveChangesAsync(default);

        Assert.False(result.IsSuccess);
        Assert.Equal("identity.conflict.email_taken", Assert.IsType<IdentityException>(result.Exception).Code);
    }

    [Fact]
    public async Task Two_contexts_adding_the_same_role_return_role_already_held_for_the_second()
    {
        var connectionString = await MigratedDatabaseAsync();
        var id = await SeedUserAsync(connectionString);
        await using var first = NewContext(connectionString);
        await using var second = NewContext(connectionString);
        var firstUser = await new UserRepository(first).GetByIdAsync(id, default);
        var secondUser = await new UserRepository(second).GetByIdAsync(id, default);
        firstUser!.AddRole(Role.Owner);
        secondUser!.AddRole(Role.Owner);

        var firstResult = await ((IIdentityUnitOfWork)first).SaveChangesAsync(default);
        var secondResult = await ((IIdentityUnitOfWork)second).SaveChangesAsync(default);

        Assert.True(firstResult.IsSuccess);
        Assert.False(secondResult.IsSuccess);
        Assert.Equal("identity.conflict.role_already_held", Assert.IsType<IdentityException>(secondResult.Exception).Code);
        Assert.Equal(2L, await Scalar(connectionString, "SELECT count(*) FROM identity.user_roles"));
    }

    [Fact]
    public async Task Users_sharing_role_instances_in_one_context_all_keep_their_roles()
    {
        var connectionString = await MigratedDatabaseAsync();
        var ids = new List<Guid>();
        await using (var context = NewContext(connectionString))
        {
            var repository = new UserRepository(context);
            foreach (var email in new[] { "a@example.com", "b@example.com", "c@example.com" })
            {
                var user = User.Register(AnEmail(email), "hash");
                user.AddRole(Role.Owner);
                user.AddRole(Role.Professional);
                ids.Add(user.Id);
                repository.Add(user);
            }

            Assert.True((await ((IIdentityUnitOfWork)context).SaveChangesAsync(default)).IsSuccess);
        }

        await using var reading = NewContext(connectionString);
        foreach (var id in ids)
        {
            var reloaded = await new UserRepository(reading).GetByIdAsync(id, default);
            Assert.Equal(["client", "owner", "professional"], reloaded!.Roles.Select(role => role.Value).Order());
        }
    }

    [Fact]
    public async Task The_same_role_added_to_several_loaded_users_is_saved_for_each()
    {
        var connectionString = await MigratedDatabaseAsync();
        var ids = new[]
        {
            await SeedUserAsync(connectionString, "a@example.com"),
            await SeedUserAsync(connectionString, "b@example.com"),
            await SeedUserAsync(connectionString, "c@example.com"),
        };
        await using (var context = NewContext(connectionString))
        {
            var repository = new UserRepository(context);
            foreach (var id in ids)
            {
                (await repository.GetByIdAsync(id, default))!.AddRole(Role.Owner);
            }

            Assert.True((await ((IIdentityUnitOfWork)context).SaveChangesAsync(default)).IsSuccess);
        }

        await using var reading = NewContext(connectionString);
        foreach (var id in ids)
        {
            var reloaded = await new UserRepository(reading).GetByIdAsync(id, default);
            Assert.Equal(["client", "owner"], reloaded!.Roles.Select(role => role.Value).Order());
        }
    }

    [Fact]
    public async Task Two_users_built_from_the_same_email_instance_return_email_taken()
    {
        var connectionString = await MigratedDatabaseAsync();
        var email = AnEmail();
        await using var context = NewContext(connectionString);
        var repository = new UserRepository(context);
        repository.Add(User.Register(email, "one"));
        repository.Add(User.Register(email, "two"));

        var result = await ((IIdentityUnitOfWork)context).SaveChangesAsync(default);

        Assert.False(result.IsSuccess);
        Assert.Equal("identity.conflict.email_taken", Assert.IsType<IdentityException>(result.Exception).Code);
        Assert.Equal(0L, await Scalar(connectionString, "SELECT count(*) FROM identity.users"));
    }

    [Fact]
    public async Task Other_database_errors_are_not_translated()
    {
        var connectionString = await MigratedDatabaseAsync();
        var user = User.Register(AnEmail(), "hash");
        await using (var context = NewContext(connectionString))
        {
            new UserRepository(context).Add(user);
            await ((IIdentityUnitOfWork)context).SaveChangesAsync(default);
        }

        await using var duplicate = NewContext(connectionString);
        duplicate.Users.Add(user);

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => ((IIdentityUnitOfWork)duplicate).SaveChangesAsync(default));

        Assert.Equal("PK_users", Assert.IsType<PostgresException>(error.InnerException).ConstraintName);
    }

    private static async Task<long> Scalar(string connectionString, string sql) => (long)(await Run(connectionString, sql))!;

    private static async Task<string> Text(string connectionString, string sql) => (string)(await Run(connectionString, sql))!;

    private static async Task<object?> Run(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }
}
