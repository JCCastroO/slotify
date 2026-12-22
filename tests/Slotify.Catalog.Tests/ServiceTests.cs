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
    public void Create_leaves_the_service_active()
    {
        Assert.True(NewService().IsActive);
    }

    [Fact]
    public void Update_changes_name_duration_and_price_but_not_identity()
    {
        var service = NewService();
        var (id, businessId) = (service.Id, service.BusinessId);

        Assert.True(service.Update(" Beard ", 45, 6000).IsSuccess);

        Assert.Equal("Beard", service.Name.Value);
        Assert.Equal(45, service.Duration.Minutes);
        Assert.Equal(6000, service.Price.InCents);
        Assert.Equal(id, service.Id);
        Assert.Equal(businessId, service.BusinessId);
    }

    [Theory]
    [InlineData(5, 0)]
    [InlineData(480, 10_000_000)]
    public void Update_accepts_the_boundaries(int minutes, int cents)
    {
        var service = NewService();

        Assert.True(service.Update("B", minutes, cents).IsSuccess);
        Assert.Equal(minutes, service.Duration.Minutes);
        Assert.Equal(cents, service.Price.InCents);
    }

    [Theory]
    [InlineData("", 30, 100, "name")]
    [InlineData("A", 4, 100, "durationMinutes")]
    [InlineData("A", 485, 100, "durationMinutes")]
    [InlineData("A", 30, -1, "priceInCents")]
    [InlineData("A", 30, 10_000_001, "priceInCents")]
    public void Update_reports_only_the_invalid_field_and_keeps_the_values(string name, int minutes, int cents, string field)
    {
        var service = NewService();

        var error = AssertInvalid(service.Update(name, minutes, cents));

        Assert.Equal([field], Fields(error).Keys);
        Assert.Equal("Haircut", service.Name.Value);
        Assert.Equal(30, service.Duration.Minutes);
        Assert.Equal(4500, service.Price.InCents);
    }

    [Fact]
    public void Update_reports_every_field_error_at_once()
    {
        var error = AssertInvalid(NewService().Update(" ", 7, -1));

        Assert.Equal(["durationMinutes", "name", "priceInCents"], Fields(error).Keys.Order());
    }

    [Fact]
    public void Deactivate_and_Reactivate_are_idempotent()
    {
        var service = NewService();

        Assert.True(service.Deactivate());
        Assert.False(service.IsActive);
        Assert.False(service.Deactivate());
        Assert.False(service.IsActive);

        Assert.True(service.Reactivate());
        Assert.True(service.IsActive);
        Assert.False(service.Reactivate());
        Assert.True(service.IsActive);
    }

    [Fact]
    public void Update_is_allowed_while_inactive_and_keeps_the_service_inactive()
    {
        var service = NewService();
        service.Deactivate();

        Assert.True(service.Update("Beard", 15, 100).IsSuccess);

        Assert.False(service.IsActive);
        Assert.Equal("Beard", service.Name.Value);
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

    private static Service NewService()
    {
        Service.Create(Guid.NewGuid(), "Haircut", 30, 4500).TryGetValue(out var service);
        return service!;
    }

    private static CatalogException AssertInvalid(OperationResult.Result<Service> result)
    {
        Assert.False(result.IsSuccess);
        return AssertInvalid(result.Exception);
    }

    private static CatalogException AssertInvalid(OperationResult.Result result)
    {
        Assert.False(result.IsSuccess);
        return AssertInvalid(result.Exception);
    }

    private static CatalogException AssertInvalid(Exception? exception)
    {
        var error = Assert.IsType<CatalogException>(exception);
        Assert.Equal("catalog.validation.service_invalid", error.Code);
        return error;
    }

    private static Dictionary<string, string[]> Fields(CatalogException error) =>
        Assert.IsType<Dictionary<string, string[]>>(error.Data[CatalogException.FieldErrorsDataKey]);
}
