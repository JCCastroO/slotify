namespace Slotify.Architecture.Tests;

public class AssemblyGuardTests
{
    public static TheoryData<string> ModuleNames() => Modules.ModuleNames();

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void Every_module_assembly_contains_its_marker_type(string module)
    {
        foreach (var layer in Modules.Layers)
        {
            var marker = Modules.LoadAssembly(module, layer)
                .GetType($"{Modules.ProjectName(module, layer)}.AssemblyReference");

            Assert.NotNull(marker);
        }
    }

    [Fact]
    public void Csproj_discovery_finds_all_module_projects()
    {
        var projects = SolutionFiles.ModuleProjectReferences();

        Assert.Equal(Modules.Names.Length * Modules.Layers.Length, projects.Count);
    }
}
