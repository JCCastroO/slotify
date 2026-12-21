using System.Text.RegularExpressions;

namespace Slotify.Architecture.Tests;

internal static partial class ProjectReferenceRules
{
    public static string ProjectNameOf(string referencePath) =>
        Path.GetFileNameWithoutExtension(referencePath.Replace('\\', '/').TrimEnd('/'));

    public static (string Module, string Layer)? ParseModuleProject(string projectName)
    {
        var match = ModuleProjectRegex().Match(projectName);
        return match.Success ? (match.Groups["module"].Value, match.Groups["layer"].Value) : null;
    }

    public static IReadOnlyList<string> Violations(IReadOnlyDictionary<string, IReadOnlyCollection<string>> referencesByProject)
    {
        var violations = new List<string>();

        foreach (var (project, references) in referencesByProject)
        {
            if (ParseModuleProject(project) is not var (sourceModule, sourceLayer))
            {
                continue;
            }

            foreach (var reference in references.Select(ProjectNameOf))
            {
                if (ParseModuleProject(reference) is not var (targetModule, targetLayer))
                {
                    continue;
                }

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
}
