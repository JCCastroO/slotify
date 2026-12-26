namespace Slotify.Architecture.Tests;

public class SharedProjectReferenceTests
{
    [Fact]
    public void Source_projects_respect_the_shared_project_reference_rules()
    {
        var violations = ProjectReferenceRules.SharedProjectViolations(SolutionFiles.SourceProjectReferences());

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void The_scan_finds_both_shared_projects_and_their_references()
    {
        var scanned = SolutionFiles.SourceProjectReferences();

        Assert.Empty(scanned[SharedProjects.Abstractions]);
        Assert.Equal(
            SharedProjects.Abstractions,
            Assert.Single(scanned[SharedProjects.EntityFramework].Select(ProjectReferenceRules.ProjectNameOf)));
    }

    [Theory]
    [InlineData("Slotify.Booking.Application")]
    [InlineData("Slotify.Payments.Application")]
    [InlineData("Slotify.Booking.Infrastructure")]
    [InlineData("Slotify.Payments.Infrastructure")]
    public void Producer_projects_do_reference_the_abstractions(string project)
    {
        Assert.Contains(
            SharedProjects.Abstractions,
            SolutionFiles.SourceProjectReferences()[project].Select(ProjectReferenceRules.ProjectNameOf));
    }

    [Theory]
    [InlineData(SharedProjects.Abstractions, "Slotify.Booking.Contracts")]
    [InlineData(SharedProjects.Abstractions, SharedProjects.EntityFramework)]
    [InlineData(SharedProjects.Abstractions, "Slotify.ServiceDefaults")]
    [InlineData(SharedProjects.EntityFramework, "Slotify.Booking.Contracts")]
    [InlineData(SharedProjects.EntityFramework, "Slotify.Payments.Domain")]
    [InlineData(SharedProjects.EntityFramework, "Slotify.ServiceDefaults")]
    [InlineData("Slotify.Booking.Domain", SharedProjects.Abstractions)]
    [InlineData("Slotify.Booking.Domain", SharedProjects.EntityFramework)]
    [InlineData("Slotify.Booking.Application", SharedProjects.EntityFramework)]
    [InlineData("Slotify.Booking.Contracts", SharedProjects.EntityFramework)]
    [InlineData("Slotify.ServiceDefaults", SharedProjects.Abstractions)]
    [InlineData("Slotify.ServiceDefaults", SharedProjects.EntityFramework)]
    [InlineData("Slotify.AppHost", SharedProjects.Abstractions)]
    [InlineData("Slotify.AppHost", SharedProjects.EntityFramework)]
    public void Forbidden_references_are_violations(string project, string target)
    {
        var violations = Check(project, target);

        Assert.Single(violations);
        Assert.StartsWith($"{project} -> ", violations[0]);
    }

    [Theory]
    [InlineData(SharedProjects.EntityFramework, SharedProjects.Abstractions)]
    [InlineData("Slotify.Booking.Application", SharedProjects.Abstractions)]
    [InlineData("Slotify.Booking.Contracts", SharedProjects.Abstractions)]
    [InlineData("Slotify.Booking.Infrastructure", SharedProjects.Abstractions)]
    [InlineData("Slotify.Booking.Infrastructure", SharedProjects.EntityFramework)]
    [InlineData("Slotify.Api", SharedProjects.Abstractions)]
    [InlineData("Slotify.Api", SharedProjects.EntityFramework)]
    public void Allowed_references_are_not_violations(string project, string target)
    {
        Assert.Empty(Check(project, target));
    }

    private static IReadOnlyList<string> Check(string project, string target) =>
        ProjectReferenceRules.SharedProjectViolations(new Dictionary<string, IReadOnlyCollection<string>>
        {
            [project] = [$@"..\{target}\{target}.csproj"],
        });
}
