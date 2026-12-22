using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class ServiceTests
{
    [Fact]
    public void Create_builds_a_service_with_a_version_7_id()
    {
        var businessId = Guid.NewGuid();

        var result = Service.Create(businessId, " Haircut ", 30, 4500);

        Assert.True(result.TryGetValue(out var service));
        Assert.Equal(7, service.Id.Version);
        Assert.Equal(businessId, service.BusinessId);
        Assert.Equal("Haircut", service.Name.Value);
        Assert.Equal(30, service.Duration.Minutes);
        Assert.Equal(4500, service.Price.InCents);
        Assert.Equal("BRL", service.Price.Currency);
    }

    [Fact]
    public void Create_allows_a_free_service()
    {
        Assert.True(Service.Create(Guid.NewGuid(), "Evaluation", 15, 0).IsSuccess);
    }

    [Fact]
    public void Create_generates_a_different_id_each_time()
    {
        Service.Create(Guid.NewGuid(), "A", 5, 0).TryGetValue(out var first);
        Service.Create(Guid.NewGuid(), "A", 5, 0).TryGetValue(out var second);

        Assert.NotEqual(first!.Id, second!.Id);
    }

    [Fact]
    public void Create_reports_every_field_error_at_once()
    {
        var error = AssertInvalid(Service.Create(Guid.NewGuid(), " ", 7, -1));

        Assert.Equal(["durationMinutes", "name", "priceInCents"], Fields(error).Keys.Order());
    }

    [Theory]
    [InlineData("", 30, 100, "name")]
    [InlineData("A", 4, 100, "durationMinutes")]
    [InlineData("A", 30, 10_000_001, "priceInCents")]
    public void Create_reports_only_the_invalid_field(string name, int minutes, int cents, string field)
    {
        var error = AssertInvalid(Service.Create(Guid.NewGuid(), name, minutes, cents));

        Assert.Equal([field], Fields(error).Keys);
    }

    [Fact]
    public void Create_throws_for_an_empty_business_id()
    {
        var exception = Assert.Throws<ArgumentException>(() => { _ = Service.Create(Guid.Empty, "A", 5, 0); });

        Assert.Equal("businessId", exception.ParamName);
    }

    [Fact]
    public void The_limit_per_business_is_100() => Assert.Equal(100, Service.MaxPerBusiness);

    [Fact]
    public void Catalog_errors_expose_the_service_codes()
    {
        Assert.Equal("catalog.conflict.service_name_taken", CatalogErrors.ServiceNameTaken.Code);
        Assert.Equal("catalog.conflict.service_limit_reached", CatalogErrors.ServiceLimitReached.Code);
        Assert.Equal("catalog.not_found.service", CatalogErrors.ServiceNotFound.Code);
    }

    private static CatalogException AssertInvalid(OperationResult.Result<Service> result)
    {
        Assert.False(result.IsSuccess);
        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal("catalog.validation.service_invalid", error.Code);
        return error;
    }

    private static Dictionary<string, string[]> Fields(CatalogException error) =>
        Assert.IsType<Dictionary<string, string[]>>(error.Data[CatalogException.FieldErrorsDataKey]);
}
