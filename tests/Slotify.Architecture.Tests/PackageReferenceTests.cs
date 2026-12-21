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

    private static Dictionary<string, IReadOnlyCollection<string>> Check(string project) =>
        new() { [project] = [PackageReferenceRules.OperationResult] };
}
