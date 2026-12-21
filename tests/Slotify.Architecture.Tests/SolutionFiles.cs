using System.Xml.Linq;

namespace Slotify.Architecture.Tests;

internal static class SolutionFiles
{
    public static string Root { get; } = FindRoot();

    public static IReadOnlyDictionary<string, IReadOnlyCollection<string>> ModuleProjectReferences()
    {
        var expected = Modules.Names
            .SelectMany(module => Modules.Layers.Select(layer => Modules.ProjectName(module, layer)))
            .ToHashSet();

        return Directory.EnumerateFiles(Path.Combine(Root, "src"), "Slotify.*.csproj", SearchOption.AllDirectories)
            .Where(path => expected.Contains(Path.GetFileNameWithoutExtension(path)))
            .ToDictionary(
                path => Path.GetFileNameWithoutExtension(path),
                path => (IReadOnlyCollection<string>)[.. XDocument.Load(path)
                    .Descendants("ProjectReference")
                    .Select(element => (string?)element.Attribute("Include"))
                    .OfType<string>()]);
    }

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Slotify.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Slotify.slnx not found above " + AppContext.BaseDirectory);
    }
}
