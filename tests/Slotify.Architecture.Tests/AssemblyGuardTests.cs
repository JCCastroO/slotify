using System.Reflection;

namespace Slotify.Architecture.Tests;

public class AssemblyGuardTests
{
    public static TheoryData<string, string> ModuleLayers() => Modules.ModuleLayers();

    [Fact]
    public void Discovered_modules_have_all_four_layers_and_include_the_known_modules()
    {
        var discovered = SolutionFiles.ModuleProjectReferences().Keys.ToHashSet();
        var expected = Modules.Names
            .SelectMany(module => Modules.Layers.Select(layer => Modules.ProjectName(module, layer)))
            .ToHashSet();
        var missing = expected.Except(discovered).Order().ToArray();

        Assert.True(
            missing.Length == 0,
            "Every module needs Domain, Application, Infrastructure and Contracts projects under src. Missing: "
            + string.Join(", ", missing));

        string[] baseline = ["Booking", "Catalog", "Identity", "Notifications", "Payments"];
        Assert.Empty(baseline.Except(Modules.Names));
    }

    [Theory]
    [MemberData(nameof(ModuleLayers))]
    public void Module_assembly_has_its_marker_type(string module, string layer)
    {
        var marker = Modules.LoadAssembly(module, layer)
            .GetType($"{Modules.ProjectName(module, layer)}.AssemblyReference");

        Assert.NotNull(marker);
    }

    [Theory]
    [MemberData(nameof(ModuleLayers))]
    public void Hand_written_types_live_in_the_namespace_of_their_project(string module, string layer)
    {
        var root = Modules.ProjectName(module, layer);

        var strays = Modules.LoadAssembly(module, layer).GetTypes()
            .Where(type => !Modules.IsCompilerGenerated(type) && !Modules.IsInNamespace(root, type.Namespace))
            .Select(type => type.FullName)
            .Order()
            .ToArray();

        Assert.True(
            strays.Length == 0,
            $"Types in {root} must live in namespace {root} or below. Found: {string.Join(", ", strays)}");
    }

    [Theory]
    [MemberData(nameof(SharedProjects.Names), MemberType = typeof(SharedProjects))]
    public void Shared_assembly_has_its_marker_type(string project)
    {
        Assert.NotNull(Assembly.Load(project).GetType($"{project}.AssemblyReference"));
    }

    [Theory]
    [MemberData(nameof(SharedProjects.Names), MemberType = typeof(SharedProjects))]
    public void Shared_types_live_in_the_namespace_of_their_project(string project)
    {
        var types = Assembly.Load(project).GetTypes().Where(type => !Modules.IsCompilerGenerated(type)).ToArray();

        Assert.NotEmpty(types);

        var strays = types
            .Where(type => !Modules.IsInNamespace(project, type.Namespace))
            .Select(type => type.FullName)
            .Order()
            .ToArray();

        Assert.True(
            strays.Length == 0,
            $"Types in {project} must live in namespace {project} or below. Found: {string.Join(", ", strays)}");
    }
}
