using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class BusinessTests
{
    [Fact]
    public void Register_creates_a_business_with_a_version_7_id()
    {
        var ownerId = Guid.NewGuid();

        var result = Business.Register(ownerId, " Acme Barbershop ", "America/Sao_Paulo");

        Assert.True(result.TryGetValue(out var business));
        Assert.Equal(7, business.Id.Version);
        Assert.Equal(ownerId, business.OwnerId);
        Assert.Equal("Acme Barbershop", business.Name.Value);
        Assert.Equal("America/Sao_Paulo", business.TimeZone.Value);
    }

    [Fact]
    public void Register_generates_a_different_id_each_time()
    {
        var ownerId = Guid.NewGuid();
        Business.Register(ownerId, "A", "UTC").TryGetValue(out var first);
        Business.Register(ownerId, "A", "UTC").TryGetValue(out var second);

        Assert.NotEqual(first!.Id, second!.Id);
    }

    [Fact]
    public void Register_reports_both_field_errors_at_once()
    {
        var result = Business.Register(Guid.NewGuid(), "  ", "E. South America Standard Time");

        var error = AssertInvalid(result);
        var fields = Assert.IsType<Dictionary<string, string[]>>(error.Data[CatalogException.FieldErrorsDataKey]);
        Assert.Equal(["name", "timeZone"], fields.Keys.Order());
        Assert.Equal("catalog.validation.business_invalid", error.Data[CatalogException.CodeDataKey]);
    }

    [Fact]
    public void Register_reports_only_the_name_when_the_time_zone_is_valid()
    {
        var error = AssertInvalid(Business.Register(Guid.NewGuid(), null, "UTC"));

        Assert.Equal(["name"], Fields(error).Keys);
    }

    [Fact]
    public void Register_reports_only_the_time_zone_when_the_name_is_valid()
    {
        var error = AssertInvalid(Business.Register(Guid.NewGuid(), "Acme", "-03:00"));

        Assert.Equal(["timeZone"], Fields(error).Keys);
    }

    [Fact]
    public void Register_throws_for_an_empty_owner_id()
    {
        var exception = Assert.Throws<ArgumentException>(() => { _ = Business.Register(Guid.Empty, "Acme", "UTC"); });

        Assert.Equal("ownerId", exception.ParamName);
    }

    [Fact]
    public void Register_reports_both_fields_for_a_name_with_a_lone_surrogate()
    {
        var error = AssertInvalid(Business.Register(Guid.NewGuid(), "a\uD800b", "-03:00"));

        Assert.Equal(["name", "timeZone"], Fields(error).Keys.Order());
    }

    private static CatalogException AssertInvalid(OperationResult.Result<Business> result)
    {
        Assert.False(result.IsSuccess);
        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal("catalog.validation.business_invalid", error.Code);
        return error;
    }

    private static Dictionary<string, string[]> Fields(CatalogException error) =>
        Assert.IsType<Dictionary<string, string[]>>(error.Data[CatalogException.FieldErrorsDataKey]);
}
