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

    private static Dictionary<string, IReadOnlyCollection<string>> Check(string project, string package = PackageReferenceRules.OperationResult) =>
        new() { [project] = [package] };
}
