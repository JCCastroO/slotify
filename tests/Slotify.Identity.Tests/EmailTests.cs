using Slotify.Identity.Domain;

namespace Slotify.Identity.Tests;

public class EmailTests
{
    [Fact]
    public void Create_trims_and_lowercases_the_value()
    {
        var result = Email.Create("  Ana.Silva@Example.COM \t");

        Assert.True(result.TryGetValue(out var email));
        Assert.Equal("ana.silva@example.com", email.Value);
    }

    [Fact]
    public void Emails_that_differ_only_by_case_and_spaces_are_equal()
    {
        Assert.Equal(Email.Create("a@b.com").TryGetValue(out var first) ? first : null, Email.Create(" A@B.COM ").TryGetValue(out var second) ? second : null);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("plain")]
    [InlineData("@example.com")]
    [InlineData("ana@")]
    [InlineData("ana@@example.com")]
    [InlineData("ana silva@example.com")]
    [InlineData("Ana <ana@example.com>")]
    [InlineData("ana@localhost")]
    public void Create_rejects_invalid_values(string? input)
    {
        var result = Email.Create(input);

        Assert.False(result.IsSuccess);
        var error = Assert.IsType<IdentityException>(result.Exception);
        Assert.Equal("identity.validation.email_invalid", error.Code);
        Assert.Equal("validation", error.Category);
    }

    [Fact]
    public void Create_accepts_exactly_254_characters()
    {
        var input = new string('a', 64) + "@" + new string('b', 63) + "." + new string('c', 63) + "." + new string('d', 57) + ".com";
        Assert.Equal(254, input.Length);

        Assert.True(Email.Create(input).IsSuccess);
    }

    [Fact]
    public void Create_rejects_more_than_254_characters()
    {
        var result = Email.Create(new string('a', 250) + "@b.com");

        Assert.False(result.IsSuccess);
        Assert.Equal("identity.validation.email_too_long", Assert.IsType<IdentityException>(result.Exception).Code);
    }

    [Fact]
    public void Length_is_checked_after_trimming()
    {
        Assert.True(Email.Create("  a@b.com" + new string(' ', 300)).IsSuccess);
    }
}
