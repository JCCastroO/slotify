namespace Slotify.Architecture.Tests;

public class PackageReferenceTests
{
    [Fact]
    public void Only_module_domain_application_and_contracts_reference_operation_result()
    {
        var violations = PackageReferenceRules.OperationResultViolations(SolutionFiles.SourcePackageReferences());

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Booking_domain_and_application_do_reference_operation_result()
    {
        var packages = SolutionFiles.SourcePackageReferences();

        Assert.Contains(PackageReferenceRules.OperationResult, packages["Slotify.Booking.Domain"]);
        Assert.Contains(PackageReferenceRules.OperationResult, packages["Slotify.Booking.Application"]);
    }

    [Theory]
    [InlineData("Slotify.ServiceDefaults")]
    [InlineData("Slotify.AppHost")]
    [InlineData("Slotify.Api")]
    [InlineData("Slotify.Booking.Infrastructure")]
    public void Other_projects_referencing_operation_result_are_violations(string project)
    {
        var violations = PackageReferenceRules.OperationResultViolations(Check(project));

        Assert.Single(violations);
        Assert.Contains(project, violations[0]);
    }

    [Theory]
    [InlineData("Slotify.Booking.Domain")]
    [InlineData("Slotify.Booking.Application")]
    [InlineData("Slotify.Booking.Contracts")]
    public void Allowed_projects_referencing_operation_result_are_not_violations(string project)
    {
        Assert.Empty(PackageReferenceRules.OperationResultViolations(Check(project)));
    }

    [Fact]
    public void Only_module_application_and_api_reference_mediatr()
    {
        var violations = PackageReferenceRules.MediatRViolations(SolutionFiles.SourcePackageReferences());

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Booking_application_does_reference_mediatr()
    {
        Assert.Contains(PackageReferenceRules.MediatR, SolutionFiles.SourcePackageReferences()["Slotify.Booking.Application"]);
    }

    [Theory]
    [InlineData("Slotify.Booking.Domain")]
    [InlineData("Slotify.Booking.Contracts")]
    [InlineData("Slotify.Booking.Infrastructure")]
    [InlineData("Slotify.ServiceDefaults")]
    [InlineData("Slotify.AppHost")]
    public void Other_projects_referencing_mediatr_are_violations(string project)
    {
        var violations = PackageReferenceRules.MediatRViolations(Check(project, PackageReferenceRules.MediatR));

        Assert.Single(violations);
        Assert.Contains(project, violations[0]);
    }

    [Theory]
    [InlineData("Slotify.Booking.Application")]
    [InlineData("Slotify.Api")]
    public void Allowed_projects_referencing_mediatr_are_not_violations(string project)
    {
        Assert.Empty(PackageReferenceRules.MediatRViolations(Check(project, PackageReferenceRules.MediatR)));
    }

    [Fact]
    public void Only_module_infrastructure_and_api_reference_ef_core_and_npgsql()
    {
        var violations = PackageReferenceRules.DataAccessViolations(SolutionFiles.SourcePackageReferences());

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Theory]
    [MemberData(nameof(Modules.ModuleNames), MemberType = typeof(Modules))]
    public void Every_module_infrastructure_references_ef_core_and_npgsql(string module)
    {
        var packages = SolutionFiles.SourcePackageReferences()[Modules.ProjectName(module, "Infrastructure")];

        Assert.Contains("Microsoft.EntityFrameworkCore", packages);
        Assert.Contains("Npgsql.EntityFrameworkCore.PostgreSQL", packages);
        Assert.Contains("Aspire.Npgsql.EntityFrameworkCore.PostgreSQL", packages);
    }

    [Theory]
    [MemberData(nameof(Modules.ModuleNames), MemberType = typeof(Modules))]
    public void No_module_infrastructure_references_another_modules_projects_except_contracts(string module)
    {
        var references = SolutionFiles.ModuleProjectReferences()[Modules.ProjectName(module, "Infrastructure")]
            .Select(ProjectReferenceRules.ProjectNameOf)
            .Select(ProjectReferenceRules.ParseModuleProject)
            .OfType<(string Module, string Layer)>();

        Assert.All(references, reference => Assert.True(reference.Module == module || reference.Layer == "Contracts"));
    }

    [Theory]
    [InlineData("Slotify.Booking.Domain", "Microsoft.EntityFrameworkCore")]
    [InlineData("Slotify.Booking.Application", "Microsoft.EntityFrameworkCore.Relational")]
    [InlineData("Slotify.Booking.Contracts", "Npgsql")]
    [InlineData("Slotify.ServiceDefaults", "Npgsql.EntityFrameworkCore.PostgreSQL")]
    [InlineData("Slotify.AppHost", "Aspire.Npgsql.EntityFrameworkCore.PostgreSQL")]
    [InlineData("Slotify.Catalog.Domain", "Microsoft.EntityFrameworkCore.Design")]
    public void Other_projects_referencing_ef_core_or_npgsql_are_violations(string project, string package)
    {
        var violations = PackageReferenceRules.DataAccessViolations(Check(project, package));

        Assert.Single(violations);
        Assert.Contains(project, violations[0]);
    }

    [Theory]
    [InlineData("Slotify.Booking.Infrastructure", "Microsoft.EntityFrameworkCore")]
    [InlineData("Slotify.Catalog.Infrastructure", "Npgsql.EntityFrameworkCore.PostgreSQL")]
    [InlineData("Slotify.Api", "Microsoft.EntityFrameworkCore")]
    public void Allowed_projects_referencing_ef_core_or_npgsql_are_not_violations(string project, string package)
    {
        Assert.Empty(PackageReferenceRules.DataAccessViolations(Check(project, package)));
    }

    [Fact]
    public void Unrelated_packages_are_not_data_access_packages()
    {
        Assert.False(PackageReferenceRules.IsDataAccessPackage("Aspire.Hosting.PostgreSQL"));
        Assert.False(PackageReferenceRules.IsDataAccessPackage("MediatR"));
    }

    [Fact]
    public void Only_identity_infrastructure_references_jwt_and_identity_model_packages()
    {
        var violations = PackageReferenceRules.TokenPackageViolations(SolutionFiles.SourcePackageReferences());

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Identity_infrastructure_does_reference_the_jwt_bearer_package()
    {
        Assert.Contains(
            "Microsoft.AspNetCore.Authentication.JwtBearer",
            SolutionFiles.SourcePackageReferences()["Slotify.Identity.Infrastructure"]);
    }

    [Theory]
    [InlineData("Slotify.Api", "Microsoft.AspNetCore.Authentication.JwtBearer")]
    [InlineData("Slotify.Identity.Application", "Microsoft.IdentityModel.JsonWebTokens")]
    [InlineData("Slotify.Identity.Domain", "System.IdentityModel.Tokens.Jwt")]
    [InlineData("Slotify.Booking.Infrastructure", "Microsoft.IdentityModel.Tokens")]
    [InlineData("Slotify.ServiceDefaults", "Microsoft.AspNetCore.Authentication.JwtBearer")]
    public void Other_projects_referencing_jwt_or_identity_model_packages_are_violations(string project, string package)
    {
        var violations = PackageReferenceRules.TokenPackageViolations(Check(project, package));

        Assert.Single(violations);
        Assert.Contains(project, violations[0]);
    }

    [Fact]
    public void Identity_infrastructure_referencing_jwt_packages_is_not_a_violation()
    {
        Assert.Empty(PackageReferenceRules.TokenPackageViolations(
            Check("Slotify.Identity.Infrastructure", "Microsoft.AspNetCore.Authentication.JwtBearer")));
    }

    [Fact]
    public void Unrelated_packages_are_not_token_packages()
    {
        Assert.False(PackageReferenceRules.IsTokenPackage("Aspire.Hosting.PostgreSQL"));
        Assert.False(PackageReferenceRules.IsTokenPackage("Microsoft.AspNetCore.Mvc.Testing"));
    }

    [Fact]
    public void The_messaging_abstractions_reference_no_package()
    {
        var packages = SolutionFiles.SourcePackageReferences();

        Assert.Contains(SharedProjects.Abstractions, packages.Keys);
        Assert.Empty(PackageReferenceRules.AbstractionsViolations(packages));
    }

    [Theory]
    [InlineData("Microsoft.Extensions.DependencyInjection.Abstractions")]
    [InlineData("Microsoft.EntityFrameworkCore")]
    public void A_package_in_the_messaging_abstractions_is_a_violation(string package)
    {
        var violations = PackageReferenceRules.AbstractionsViolations(Check(SharedProjects.Abstractions, package));

        Assert.Single(violations);
        Assert.Contains(SharedProjects.Abstractions, violations[0]);
    }

    [Theory]
    [InlineData("Microsoft.EntityFrameworkCore")]
    [InlineData("Npgsql.EntityFrameworkCore.PostgreSQL")]
    public void The_ef_core_building_block_may_reference_ef_core_and_npgsql(string package)
    {
        Assert.Empty(PackageReferenceRules.DataAccessViolations(Check(SharedProjects.EntityFramework, package)));
    }

    [Theory]
    [InlineData(SharedProjects.Abstractions)]
    [InlineData(SharedProjects.EntityFramework + ".Extra")]
    public void Only_the_exact_ef_core_building_block_name_is_allowed_data_access(string project)
    {
        Assert.Single(PackageReferenceRules.DataAccessViolations(Check(project, "Microsoft.EntityFrameworkCore")));
    }

    private static Dictionary<string, IReadOnlyCollection<string>> Check(string project, string package = PackageReferenceRules.OperationResult) =>
        new() { [project] = [package] };
}
