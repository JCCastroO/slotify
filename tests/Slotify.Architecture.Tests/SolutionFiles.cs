using System.Xml.Linq;

namespace Slotify.Architecture.Tests;

internal static class SolutionFiles
{
    public static string Root { get; } = FindRoot();

    public static IReadOnlyDictionary<string, IReadOnlyCollection<string>> ModuleProjectReferences() =>
        Directory.EnumerateFiles(Path.Combine(Root, "src"), "Slotify.*.csproj", SearchOption.AllDirectories)
            .Where(path => ProjectReferenceRules.ParseModuleProject(Path.GetFileNameWithoutExtension(path)) is not null)
            .ToDictionary(
                path => Path.GetFileNameWithoutExtension(path),
                path => (IReadOnlyCollection<string>)[.. XDocument.Load(path)
                    .Descendants("ProjectReference")
                    .Select(element => (string?)element.Attribute("Include"))
                    .OfType<string>()]);

    public static IReadOnlyDictionary<string, IReadOnlyCollection<string>> SourceProjectReferences() =>
        Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.csproj", SearchOption.AllDirectories)
            .ToDictionary(
                path => Path.GetFileNameWithoutExtension(path),
                path => (IReadOnlyCollection<string>)[.. XDocument.Load(path)
                    .Descendants("ProjectReference")
                    .Select(element => (string?)element.Attribute("Include"))
                    .OfType<string>()]);

    public static IReadOnlyDictionary<string, IReadOnlyCollection<string>> SourcePackageReferences() =>
        Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.csproj", SearchOption.AllDirectories)
            .ToDictionary(
                path => Path.GetFileNameWithoutExtension(path),
                path => (IReadOnlyCollection<string>)[.. XDocument.Load(path)
                    .Descendants("PackageReference")
                    .Select(element => (string?)element.Attribute("Include"))
                    .OfType<string>()]);

    public static IReadOnlyDictionary<string, IReadOnlyCollection<string>> SourceFrameworkReferences() =>
        Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.csproj", SearchOption.AllDirectories)
            .ToDictionary(
                path => Path.GetFileNameWithoutExtension(path),
                path => (IReadOnlyCollection<string>)[.. XDocument.Load(path)
                    .Descendants("FrameworkReference")
                    .Select(element => (string?)element.Attribute("Include"))
                    .OfType<string>()]);

    public static IReadOnlyDictionary<string, IReadOnlyCollection<string>> SharedBuildFrameworkReferences() =>
        Directory.EnumerateFiles(Root, "Directory.Build.*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".props", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".targets", StringComparison.OrdinalIgnoreCase))
            .Where(path => !path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .ToDictionary(
                path => Path.GetRelativePath(Root, path),
                path => (IReadOnlyCollection<string>)[.. XDocument.Load(path)
                    .Descendants("FrameworkReference")
                    .Select(element => (string?)element.Attribute("Include"))
                    .OfType<string>()]);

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
