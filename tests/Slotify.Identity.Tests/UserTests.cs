using Slotify.Identity.Domain;

namespace Slotify.Identity.Tests;

public class UserTests
{
    private static Email AnEmail() => Email.Create("ana@example.com").TryGetValue(out var email) ? email : throw new InvalidOperationException();

    [Fact]
    public void Register_creates_a_client_with_a_version_7_id()
    {
        var user = User.Register(AnEmail(), "hash");

        Assert.Equal(7, user.Id.Version);
        Assert.Equal("ana@example.com", user.Email.Value);
        Assert.Equal("hash", user.PasswordHash);
        Assert.Equal([Role.Client], user.Roles);
    }

    [Fact]
    public void Register_generates_distinct_ids()
    {
        Assert.NotEqual(User.Register(AnEmail(), "hash").Id, User.Register(AnEmail(), "hash").Id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Register_requires_a_password_hash(string hash)
    {
        Assert.ThrowsAny<ArgumentException>(() => User.Register(AnEmail(), hash));
    }

    [Fact]
    public void AddRole_adds_a_new_role_and_keeps_the_others()
    {
        var user = User.Register(AnEmail(), "hash");

        user.AddRole(Role.Owner);

        Assert.Equal(2, user.Roles.Count);
        Assert.Contains(Role.Client, user.Roles);
        Assert.Contains(Role.Owner, user.Roles);
    }

    [Fact]
    public void AddRole_with_a_held_role_changes_nothing()
    {
        var user = User.Register(AnEmail(), "hash");
        user.AddRole(Role.Professional);

        user.AddRole(Role.Professional);
        user.AddRole(Role.Client);

        Assert.Equal(2, user.Roles.Count);
    }

    [Fact]
    public void User_exposes_no_operation_to_remove_a_role()
    {
        var names = typeof(User).GetMethods().Select(method => method.Name);

        Assert.DoesNotContain(names, name => name.Contains("Remove", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(typeof(User).GetProperty(nameof(User.Roles))!.PropertyType.GetInterfaces(), i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ICollection<>));
    }
}
