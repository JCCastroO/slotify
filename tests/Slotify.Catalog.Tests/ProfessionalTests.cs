using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class ProfessionalTests
{
    [Fact]
    public void Register_builds_a_professional_with_a_version_7_id()
    {
        var businessId = Guid.NewGuid();

        var result = Professional.Register(businessId, " Ana ");

        Assert.True(result.TryGetValue(out var professional));
        Assert.Equal(7, professional.Id.Version);
        Assert.Equal(businessId, professional.BusinessId);
        Assert.Equal("Ana", professional.Name.Value);
    }

    [Fact]
    public void Register_generates_a_different_id_each_time()
    {
        Professional.Register(Guid.NewGuid(), "Ana").TryGetValue(out var first);
        Professional.Register(Guid.NewGuid(), "Ana").TryGetValue(out var second);

        Assert.NotEqual(first!.Id, second!.Id);
    }

    [Fact]
    public void Register_allows_two_professionals_with_the_same_name_in_a_business()
    {
        var businessId = Guid.NewGuid();

        Assert.True(Professional.Register(businessId, "Ana").IsSuccess);
        Assert.True(Professional.Register(businessId, "Ana").IsSuccess);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Register_reports_the_name_field_when_invalid(string? name)
    {
        var result = Professional.Register(Guid.NewGuid(), name);

        Assert.False(result.IsSuccess);
        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal("catalog.validation.professional_invalid", error.Code);
        var fields = Assert.IsType<Dictionary<string, string[]>>(error.Data[CatalogException.FieldErrorsDataKey]);
        Assert.Equal(["name"], fields.Keys);
    }

    [Fact]
    public void Register_throws_for_an_empty_business_id()
    {
        var exception = Assert.Throws<ArgumentException>(() => { _ = Professional.Register(Guid.Empty, "Ana"); });

        Assert.Equal("businessId", exception.ParamName);
        Assert.DoesNotContain("Ana", exception.Message);
    }

    private static Professional AProfessional(Guid businessId) =>
        Professional.Register(businessId, "Ana").TryGetValue(out var professional) ? professional : throw new InvalidOperationException();

    private static Service AService(Guid businessId, string name = "Cut") =>
        Service.Create(businessId, name, 30, 5000).TryGetValue(out var service) ? service : throw new InvalidOperationException();

    [Fact]
    public void A_new_professional_performs_no_services() => Assert.Empty(AProfessional(Guid.NewGuid()).ServiceIds);

    [Fact]
    public void AssignService_adds_a_service_of_the_same_business()
    {
        var businessId = Guid.NewGuid();
        var professional = AProfessional(businessId);
        var service = AService(businessId);

        Assert.True(professional.AssignService(service).IsSuccess);

        Assert.Equal([service.Id], professional.ServiceIds);
    }

    [Fact]
    public void AssignService_is_a_no_op_when_already_assigned()
    {
        var businessId = Guid.NewGuid();
        var professional = AProfessional(businessId);
        var service = AService(businessId);
        professional.AssignService(service);

        Assert.True(professional.AssignService(service).IsSuccess);

        Assert.Single(professional.ServiceIds);
    }

    [Fact]
    public void AssignService_keeps_several_distinct_services()
    {
        var businessId = Guid.NewGuid();
        var professional = AProfessional(businessId);
        var first = AService(businessId, "Cut");
        var second = AService(businessId, "Beard");

        professional.AssignService(first);
        professional.AssignService(second);

        Assert.Equal(new[] { first.Id, second.Id }.Order(), professional.ServiceIds.Order());
    }

    [Fact]
    public void AssignService_rejects_a_service_of_another_business_as_not_found()
    {
        var professional = AProfessional(Guid.NewGuid());

        var result = professional.AssignService(AService(Guid.NewGuid()));

        Assert.False(result.IsSuccess);
        Assert.Equal("catalog.not_found.service", Assert.IsType<CatalogException>(result.Exception).Code);
        Assert.Empty(professional.ServiceIds);
    }

    [Fact]
    public void The_already_assigned_signal_has_its_own_code() =>
        Assert.Equal("catalog.conflict.service_already_assigned", CatalogErrors.ServiceAlreadyAssigned.Code);

    [Fact]
    public void The_limit_per_business_is_50() => Assert.Equal(50, Professional.MaxPerBusiness);

    [Fact]
    public void Catalog_errors_expose_the_professional_codes()
    {
        Assert.Equal("catalog.conflict.professional_limit_reached", CatalogErrors.ProfessionalLimitReached.Code);
        Assert.Equal("catalog.not_found.professional", CatalogErrors.ProfessionalNotFound.Code);
    }

    [Fact]
    public void ToString_does_not_reveal_the_name()
    {
        Professional.Register(Guid.NewGuid(), "Maria Souza").TryGetValue(out var professional);

        Assert.DoesNotContain("Maria", professional!.ToString());
        Assert.DoesNotContain("Souza", professional.ToString());
    }

    [Fact]
    public void Register_has_no_user_id_parameter()
    {
        var parameters = typeof(Professional).GetMethod(nameof(Professional.Register))!.GetParameters();

        Assert.Equal(["businessId", "name"], parameters.Select(p => p.Name));
    }
}
