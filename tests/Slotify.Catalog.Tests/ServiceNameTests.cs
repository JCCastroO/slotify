using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class ServiceNameTests
{
    [Fact]
    public void Create_trims_and_normalizes_to_nfc()
    {
        Assert.Equal("Haircut", Valid("  Haircut\t").Value);
        Assert.Equal("Caf\u00e9", Valid("Cafe\u0301").Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void Create_accepts_the_boundary_lengths(int length) =>
        Assert.Equal(length, Valid(new string('a', length)).Value.Length);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a\u0000b")]
    [InlineData("a\nb")]
    public void Create_rejects_invalid_names(string? input) =>
        Assert.False(ServiceName.Create(input).IsSuccess);

    [Fact]
    public void Create_rejects_a_name_over_100_characters() =>
        Assert.False(ServiceName.Create(new string('a', 101)).IsSuccess);

    [Fact]
    public void Create_rejects_a_lone_surrogate() =>
        Assert.False(ServiceName.Create("a" + (char)0xD800 + "b").IsSuccess);

    private static ServiceName Valid(string input)
    {
        Assert.True(ServiceName.Create(input).TryGetValue(out var name));
        return name;
    }
}
