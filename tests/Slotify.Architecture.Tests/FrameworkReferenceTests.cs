namespace Slotify.Architecture.Tests;

public class FrameworkReferenceTests
{
    [Fact]
    public void No_module_domain_or_contracts_references_the_asp_net_core_framework()
    {
        var violations = FrameworkReferenceRules.AspNetCoreViolations(SolutionFiles.SourceFrameworkReferences());

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Framework_reference_scan_finds_every_module_domain_and_contracts_project()
    {
        var scanned = SolutionFiles.SourceFrameworkReferences();

        Assert.NotEmpty(Modules.Names);
        foreach (var module in Modules.Names)
        {
            Assert.Contains(Modules.ProjectName(module, "Domain"), scanned.Keys);
            Assert.Contains(Modules.ProjectName(module, "Contracts"), scanned.Keys);
        }
    }

    [Theory]
    [MemberData(nameof(Modules.ModuleNames), MemberType = typeof(Modules))]
    public void Framework_reference_scan_reads_the_asp_net_core_reference_of_module_infrastructure(string module)
    {
        Assert.Contains(
            FrameworkReferenceRules.AspNetCore,
            SolutionFiles.SourceFrameworkReferences()[Modules.ProjectName(module, "Infrastructure")]);
    }

    [Fact]
    public void Shared_build_files_do_not_add_the_asp_net_core_framework_to_every_project()
    {
        var shared = SolutionFiles.SharedBuildFrameworkReferences();

        Assert.Contains(shared.Keys, path => Path.GetFileName(path) == "Directory.Build.props");
        Assert.All(shared, entry => Assert.DoesNotContain(FrameworkReferenceRules.AspNetCore, entry.Value));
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

    [Fact]
    public void The_messaging_abstractions_reference_no_framework()
    {
        var frameworks = SolutionFiles.SourceFrameworkReferences();

        Assert.Contains(SharedProjects.Abstractions, frameworks.Keys);
        Assert.Empty(FrameworkReferenceRules.AbstractionsViolations(frameworks));
    }

    [Fact]
    public void A_framework_in_the_messaging_abstractions_is_a_violation()
    {
        var violations = FrameworkReferenceRules.AbstractionsViolations(Check(SharedProjects.Abstractions));

        Assert.Single(violations);
        Assert.Contains(SharedProjects.Abstractions, violations[0]);
    }

    private static Dictionary<string, IReadOnlyCollection<string>> Check(string project) =>
        new() { [project] = [FrameworkReferenceRules.AspNetCore] };
}
