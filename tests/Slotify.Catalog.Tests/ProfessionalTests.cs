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

    [Fact]
    public void Register_leaves_the_professional_active() => Assert.True(AProfessional(Guid.NewGuid()).IsActive);

    [Fact]
    public void Rename_changes_the_name_but_not_identity()
    {
        var professional = AProfessional(Guid.NewGuid());
        var (id, businessId) = (professional.Id, professional.BusinessId);

        Assert.True(professional.Rename(" Maria ").IsSuccess);

        Assert.Equal("Maria", professional.Name.Value);
        Assert.Equal(id, professional.Id);
        Assert.Equal(businessId, professional.BusinessId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Rename_reports_the_name_field_and_keeps_the_name_when_invalid(string? name)
    {
        var professional = AProfessional(Guid.NewGuid());

        var result = professional.Rename(name);

        Assert.False(result.IsSuccess);
        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal("catalog.validation.professional_invalid", error.Code);
        var fields = Assert.IsType<Dictionary<string, string[]>>(error.Data[CatalogException.FieldErrorsDataKey]);
        Assert.Equal(["name"], fields.Keys);
        Assert.Equal("Ana", professional.Name.Value);
    }

    [Fact]
    public void Rename_rejects_a_name_over_the_maximum_length_and_keeps_the_name()
    {
        var professional = AProfessional(Guid.NewGuid());

        var result = professional.Rename(new string('a', ProfessionalName.MaxLength + 1));

        Assert.False(result.IsSuccess);
        Assert.Equal("Ana", professional.Name.Value);
    }

    [Fact]
    public void Rename_does_not_reveal_the_name_in_the_error_message()
    {
        var result = AProfessional(Guid.NewGuid()).Rename(new string('x', ProfessionalName.MaxLength + 1));

        Assert.DoesNotContain("xxx", result.Exception!.Message);
    }

    [Fact]
    public void Deactivate_and_Reactivate_are_idempotent()
    {
        var professional = AProfessional(Guid.NewGuid());

        Assert.True(professional.Deactivate());
        Assert.False(professional.IsActive);
        Assert.False(professional.Deactivate());
        Assert.False(professional.IsActive);

        Assert.True(professional.Reactivate());
        Assert.True(professional.IsActive);
        Assert.False(professional.Reactivate());
        Assert.True(professional.IsActive);
    }

    [Fact]
    public void Rename_is_allowed_while_inactive_and_keeps_the_professional_inactive()
    {
        var professional = AProfessional(Guid.NewGuid());
        professional.Deactivate();

        Assert.True(professional.Rename("Maria").IsSuccess);

        Assert.False(professional.IsActive);
        Assert.Equal("Maria", professional.Name.Value);
    }

    [Fact]
    public void ToString_does_not_reveal_the_name_after_a_rename()
    {
        var professional = AProfessional(Guid.NewGuid());
        professional.Rename("Maria Souza");

        Assert.DoesNotContain("Maria", professional.ToString());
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
    public void UnassignService_removes_an_assigned_service_and_reports_it()
    {
        var businessId = Guid.NewGuid();
        var professional = AProfessional(businessId);
        var kept = AService(businessId, "Cut");
        var removed = AService(businessId, "Beard");
        professional.AssignService(kept);
        professional.AssignService(removed);

        Assert.True(professional.UnassignService(removed.Id));

        Assert.Equal([kept.Id], professional.ServiceIds);
    }

    [Fact]
    public void UnassignService_is_a_no_op_when_not_assigned()
    {
        var professional = AProfessional(Guid.NewGuid());

        Assert.False(professional.UnassignService(Guid.NewGuid()));
    }

    [Fact]
    public void UnassignService_works_when_professional_and_service_are_inactive()
    {
        var businessId = Guid.NewGuid();
        var professional = AProfessional(businessId);
        var service = AService(businessId);
        professional.AssignService(service);
        service.Deactivate();
        professional.Deactivate();

        Assert.True(professional.UnassignService(service.Id));

        Assert.Empty(professional.ServiceIds);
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
    public void AssignService_rejects_an_inactive_service()
    {
        var businessId = Guid.NewGuid();
        var professional = AProfessional(businessId);
        var service = AService(businessId);
        service.Deactivate();

        var result = professional.AssignService(service);

        Assert.Equal("catalog.conflict.service_inactive", Assert.IsType<CatalogException>(result.Exception).Code);
        Assert.Empty(professional.ServiceIds);
    }

    [Fact]
    public void AssignService_rejects_an_inactive_professional()
    {
        var businessId = Guid.NewGuid();
        var professional = AProfessional(businessId);
        var service = AService(businessId);
        professional.Deactivate();

        var result = professional.AssignService(service);

        Assert.Equal("catalog.conflict.professional_inactive", Assert.IsType<CatalogException>(result.Exception).Code);
        Assert.Empty(professional.ServiceIds);
    }

    [Fact]
    public void AssignService_reports_the_inactive_service_first_when_both_are_inactive()
    {
        var businessId = Guid.NewGuid();
        var professional = AProfessional(businessId);
        var service = AService(businessId);
        service.Deactivate();
        professional.Deactivate();

        var result = professional.AssignService(service);

        Assert.Equal("catalog.conflict.service_inactive", Assert.IsType<CatalogException>(result.Exception).Code);
    }

    [Fact]
    public void AssignService_is_a_no_op_success_for_an_existing_pair_even_when_both_are_inactive()
    {
        var businessId = Guid.NewGuid();
        var professional = AProfessional(businessId);
        var service = AService(businessId);
        professional.AssignService(service);
        service.Deactivate();
        professional.Deactivate();

        Assert.True(professional.AssignService(service).IsSuccess);

        Assert.Equal([service.Id], professional.ServiceIds);
    }

    [Fact]
    public void AssignService_checks_the_business_before_the_active_flags()
    {
        var professional = AProfessional(Guid.NewGuid());
        var foreign = AService(Guid.NewGuid());
        foreign.Deactivate();

        var result = professional.AssignService(foreign);

        Assert.Equal("catalog.not_found.service", Assert.IsType<CatalogException>(result.Exception).Code);
    }

    [Fact]
    public void The_inactive_signals_have_their_own_codes()
    {
        Assert.Equal("catalog.conflict.service_inactive", CatalogErrors.ServiceInactive.Code);
        Assert.Equal("catalog.conflict.professional_inactive", CatalogErrors.ProfessionalInactive.Code);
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
