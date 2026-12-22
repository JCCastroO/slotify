using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class ProfessionalNameTests
{
    [Fact]
    public void Create_trims_and_normalizes_to_nfc()
    {
        Assert.Equal("Ana", Valid("  Ana\t").Value);
        Assert.Equal("Jos\u00e9", Valid("Jose\u0301").Value);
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
        Assert.False(ProfessionalName.Create(input).IsSuccess);

    [Fact]
    public void Create_rejects_a_name_over_100_characters() =>
        Assert.False(ProfessionalName.Create(new string('a', 101)).IsSuccess);

    [Fact]
    public void Create_rejects_a_lone_surrogate() =>
        Assert.False(ProfessionalName.Create("a" + (char)0xD800 + "b").IsSuccess);

    [Fact]
    public void Create_reports_professional_invalid_on_the_name_field()
    {
        var result = ProfessionalName.Create(" ");

        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal("catalog.validation.professional_invalid", error.Code);
        var fields = Assert.IsType<Dictionary<string, string[]>>(error.Data[CatalogException.FieldErrorsDataKey]);
        Assert.Equal(["name"], fields.Keys);
    }

    [Fact]
    public void Error_does_not_leak_the_rejected_input()
    {
        var input = "Secret\nPerson";

        var error = Assert.IsType<CatalogException>(ProfessionalName.Create(input).Exception);

        Assert.DoesNotContain("Secret", error.Message);
        Assert.DoesNotContain("Secret", error.ToString());
    }

    [Fact]
    public void ToString_does_not_reveal_the_name()
    {
        var name = Valid("Maria Souza");

        Assert.DoesNotContain("Maria", name.ToString());
        Assert.DoesNotContain("Souza", name.ToString());
    }

    private static ProfessionalName Valid(string input)
    {
        Assert.True(ProfessionalName.Create(input).TryGetValue(out var name));
        return name;
    }
}
