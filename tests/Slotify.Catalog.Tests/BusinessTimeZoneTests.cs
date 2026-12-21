using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class BusinessTimeZoneTests
{
    [Theory]
    [InlineData("America/Sao_Paulo")]
    [InlineData("UTC")]
    [InlineData("Etc/GMT+3")]
    [InlineData("Etc/UTC")]
    [InlineData("Europe/Lisbon")]
    public void Create_accepts_iana_ids_exactly_as_given(string input)
    {
        var result = BusinessTimeZone.Create(input);

        Assert.True(result.TryGetValue(out var zone));
        Assert.Equal(input, zone.Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("E. South America Standard Time")]
    [InlineData("Pacific Standard Time")]
    [InlineData("-03:00")]
    [InlineData("UTC-03")]
    [InlineData("america/sao_paulo")]
    [InlineData("AMERICA/SAO_PAULO")]
    [InlineData("Mars/Olympus_Mons")]
    [InlineData("America/Sao_Paulo ")]
    [InlineData("../../etc/passwd")]
    [InlineData("America/../America/Sao_Paulo")]
    [InlineData("/usr/share/zoneinfo/UTC")]
    [InlineData("America\\Sao_Paulo")]
    [InlineData("America/Sao_Paulo\0")]
    public void Create_rejects_invalid_values(string? input)
    {
        var result = BusinessTimeZone.Create(input);

        Assert.False(result.IsSuccess);
        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal("catalog.validation.business_invalid", error.Code);
    }

    [Fact]
    public void Create_rejects_more_than_64_characters()
    {
        Assert.False(BusinessTimeZone.Create("America/" + new string('a', 60)).IsSuccess);
    }
}
