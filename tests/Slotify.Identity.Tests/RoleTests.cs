using Slotify.Identity.Domain;

namespace Slotify.Identity.Tests;

public class RoleTests
{
    [Fact]
    public void There_are_exactly_three_roles()
    {
        Assert.Equal(["client", "professional", "owner"], Role.All.Select(role => role.Value));
    }

    [Theory]
    [InlineData("client")]
    [InlineData("professional")]
    [InlineData("owner")]
    public void Parse_accepts_the_known_values(string value)
    {
        Assert.True(Role.Parse(value).TryGetValue(out var role));
        Assert.Equal(value, role.Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Owner")]
    [InlineData("admin")]
    public void Parse_rejects_anything_else(string? value)
    {
        var result = Role.Parse(value);

        Assert.False(result.IsSuccess);
        Assert.Equal("identity.validation.role_invalid", Assert.IsType<IdentityException>(result.Exception).Code);
    }

    [Fact]
    public void Errors_carry_the_code_in_exception_data()
    {
        Assert.Equal("identity.conflict.email_taken", IdentityErrors.EmailTaken.Data[IdentityException.CodeDataKey]);
        Assert.Equal("conflict", IdentityErrors.RoleAlreadyHeld.Category);
    }
}
