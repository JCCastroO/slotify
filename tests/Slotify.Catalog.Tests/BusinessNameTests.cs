using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class BusinessNameTests
{
    [Fact]
    public void Create_trims_and_keeps_the_casing()
    {
        Assert.Equal("Acme", Valid("Acme ").Value);
        Assert.Equal(Valid("Acme").Value, Valid("  Acme\t").Value);
        Assert.NotEqual(Valid("Acme").Value, Valid("ACME").Value);
    }

    [Fact]
    public void Composed_and_decomposed_characters_give_the_same_value()
    {
        var composed = Valid("Caf\u00e9");
        var decomposed = Valid("Cafe\u0301");

        Assert.Equal(composed.Value, decomposed.Value);
        Assert.Equal("Caf\u00e9", decomposed.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void Create_accepts_the_boundary_lengths(int length)
    {
        Assert.Equal(length, Valid(new string('a', length)).Value.Length);
    }

    [Fact]
    public void Create_measures_the_length_after_trim()
    {
        Assert.Equal(100, Valid(" " + new string('a', 100) + " ").Value.Length);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    [InlineData("Acme\nSalon")]
    [InlineData("Acme\u0000")]
    [InlineData("Ac\rme")]
    [InlineData("Ac\u007fme")]
    public void Create_rejects_empty_whitespace_and_control_characters(string? input)
    {
        AssertInvalid(BusinessName.Create(input));
    }

    [Fact]
    public void Create_rejects_more_than_100_characters()
    {
        AssertInvalid(BusinessName.Create(new string('a', 101)));
    }

    [Fact]
    public void Create_rejects_invalid_utf16_without_throwing()
    {
        foreach (var input in new[] { "a\uD800b", "\uDC00", "a\uDC00\uD800b", "ab\uD800" })
        {
            AssertInvalid(BusinessName.Create(input));
        }
    }

    [Fact]
    public void Create_accepts_a_valid_surrogate_pair()
    {
        Assert.Equal("Caf\uD83D\uDE00", Valid("Caf\uD83D\uDE00").Value);
    }

    private static BusinessName Valid(string input)
    {
        Assert.True(BusinessName.Create(input).TryGetValue(out var name));
        return name;
    }

    private static void AssertInvalid(OperationResult.Result<BusinessName> result)
    {
        Assert.False(result.IsSuccess);
        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal("catalog.validation.business_invalid", error.Code);
        Assert.Equal("validation", error.Category);
    }
}
