namespace Slotify.Architecture.Tests;

public class FrameworkReferenceTests
{
    [Fact]
    public void No_module_domain_or_contracts_references_the_asp_net_core_framework()
    {
        var violations = FrameworkReferenceRules.AspNetCoreViolations(SolutionFiles.SourceFrameworkReferences());

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Theory]
    [InlineData("Slotify.Booking.Domain")]
    [InlineData("Slotify.Catalog.Domain")]
    [InlineData("Slotify.Payments.Contracts")]
    public void Domain_or_contracts_referencing_asp_net_core_are_violations(string project)
    {
        var violations = FrameworkReferenceRules.AspNetCoreViolations(Check(project));

        Assert.Single(violations);
        Assert.Contains(project, violations[0]);
    }

    [Theory]
    [InlineData("Slotify.Booking.Infrastructure")]
    [InlineData("Slotify.ServiceDefaults")]
    [InlineData("Slotify.Api")]
    public void Other_projects_referencing_asp_net_core_are_not_violations(string project)
    {
        Assert.Empty(FrameworkReferenceRules.AspNetCoreViolations(Check(project)));
    }

    private static Dictionary<string, IReadOnlyCollection<string>> Check(string project) =>
        new() { [project] = [FrameworkReferenceRules.AspNetCore] };
}
