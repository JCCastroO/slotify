namespace Slotify.Architecture.Tests;

public class ProjectReferenceTests
{
    [Fact]
    public void Module_projects_reference_only_what_the_rules_allow()
    {
        var violations = ProjectReferenceRules.Violations(SolutionFiles.ModuleProjectReferences());

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Theory]
    [InlineData(@"..\..\catalog\Slotify.Catalog.Domain\Slotify.Catalog.Domain.csproj")]
    [InlineData("../../catalog/Slotify.Catalog.Domain/Slotify.Catalog.Domain.csproj")]
    public void Cross_module_reference_to_internals_is_a_violation_with_either_slash(string reference)
    {
        var violations = Check("Slotify.Booking.Application", reference);

        Assert.Single(violations);
        Assert.Contains("module boundary", violations[0]);
    }

    [Theory]
    [InlineData(@"..\..\catalog\Slotify.Catalog.Contracts\Slotify.Catalog.Contracts.csproj")]
    [InlineData("../../catalog/Slotify.Catalog.Contracts/Slotify.Catalog.Contracts.csproj")]
    [InlineData(@"..\Slotify.Booking.Domain\Slotify.Booking.Domain.csproj")]
    [InlineData(@"..\..\Slotify.ServiceDefaults\Slotify.ServiceDefaults.csproj")]
    public void Allowed_references_are_not_violations(string reference)
    {
        Assert.Empty(Check("Slotify.Booking.Application", reference));
    }

    [Theory]
    [InlineData("Slotify.Booking.Domain", @"..\Slotify.Booking.Application\Slotify.Booking.Application.csproj", "Domain must not depend on Application")]
    [InlineData("Slotify.Booking.Domain", "../Slotify.Booking.Infrastructure/Slotify.Booking.Infrastructure.csproj", "Domain must not depend on Infrastructure")]
    [InlineData("Slotify.Booking.Application", @"..\Slotify.Booking.Infrastructure\Slotify.Booking.Infrastructure.csproj", "Application must not depend on Infrastructure")]
    public void Layer_violations_are_reported(string project, string reference, string expected)
    {
        var violations = Check(project, reference);

        Assert.Single(violations);
        Assert.Contains(expected, violations[0]);
    }

    private static IReadOnlyList<string> Check(string project, string reference) =>
        ProjectReferenceRules.Violations(new Dictionary<string, IReadOnlyCollection<string>>
        {
            [project] = [reference],
        });
}
