using System.Text.RegularExpressions;

namespace Slotify.Architecture.Tests;

internal static partial class ProjectReferenceRules
{
    public static string ProjectNameOf(string referencePath) =>
        Path.GetFileNameWithoutExtension(referencePath.Replace('\\', '/').TrimEnd('/'));

    public static IReadOnlyList<string> Violations(IReadOnlyDictionary<string, IReadOnlyCollection<string>> referencesByProject)
    {
        var violations = new List<string>();

        foreach (var (project, references) in referencesByProject)
        {
            var source = ModuleProject.Match(project);
            if (!source.Success)
            {
                continue;
            }

            foreach (var reference in references.Select(ProjectNameOf))
            {
                var target = ModuleProject.Match(reference);
                if (!target.Success)
                {
                    continue;
                }

                var sourceModule = source.Groups["module"].Value;
                var sourceLayer = source.Groups["layer"].Value;
                var targetModule = target.Groups["module"].Value;
                var targetLayer = target.Groups["layer"].Value;

                if (sourceModule != targetModule && targetLayer != "Contracts")
                {
                    violations.Add($"{project} -> {reference}: module boundary, only Contracts may be referenced across modules");
                }

                if (sourceLayer == "Domain" && targetLayer is "Application" or "Infrastructure")
                {
                    violations.Add($"{project} -> {reference}: Domain must not depend on {targetLayer}");
                }

                if (sourceLayer == "Application" && targetLayer == "Infrastructure")
                {
                    violations.Add($"{project} -> {reference}: Application must not depend on Infrastructure");
                }
            }
        }

        return violations;
    }

    [GeneratedRegex(@"^Slotify\.(?<module>[^.]+)\.(?<layer>Domain|Application|Infrastructure|Contracts)$")]
    private static partial Regex ModuleProjectRegex();

    private static readonly Regex ModuleProject = ModuleProjectRegex();
}
