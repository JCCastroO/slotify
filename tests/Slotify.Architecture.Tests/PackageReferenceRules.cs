namespace Slotify.Architecture.Tests;

internal static class PackageReferenceRules
{
    public const string OperationResult = "Divino.OperationResult";

    public const string MediatR = "MediatR";

    private const string Api = "Slotify.Api";

    private static readonly string[] AllowedLayers = ["Domain", "Application", "Contracts"];

    private static readonly string[] DataAccessPackagePrefixes = ["Microsoft.EntityFrameworkCore", "Npgsql", "Aspire.Npgsql"];

    private const string IdentityInfrastructure = "Slotify.Identity.Infrastructure";

    private static readonly string[] TokenPackagePrefixes =
        ["Microsoft.AspNetCore.Authentication.JwtBearer", "Microsoft.IdentityModel", "System.IdentityModel"];

    public static IReadOnlyList<string> OperationResultViolations(IReadOnlyDictionary<string, IReadOnlyCollection<string>> packagesByProject) =>
    [
        .. packagesByProject
            .Where(entry => entry.Value.Contains(OperationResult, StringComparer.OrdinalIgnoreCase))
            .Where(entry => ProjectReferenceRules.ParseModuleProject(entry.Key) is not (_, var layer) || !AllowedLayers.Contains(layer))
            .Select(entry => $"{entry.Key}: only module Domain, Application and Contracts projects may reference {OperationResult}"),
    ];

    public static IReadOnlyList<string> MediatRViolations(IReadOnlyDictionary<string, IReadOnlyCollection<string>> packagesByProject) =>
    [
        .. packagesByProject
            .Where(entry => entry.Value.Contains(MediatR, StringComparer.OrdinalIgnoreCase))
            .Where(entry => entry.Key != Api
                && (ProjectReferenceRules.ParseModuleProject(entry.Key) is not (_, var layer) || layer != "Application"))
            .Select(entry => $"{entry.Key}: only module Application projects and {Api} may reference {MediatR}"),
    ];

    public static IReadOnlyList<string> DataAccessViolations(IReadOnlyDictionary<string, IReadOnlyCollection<string>> packagesByProject) =>
    [
        .. packagesByProject
            .Where(entry => entry.Value.Any(IsDataAccessPackage))
            .Where(entry => entry.Key != Api && entry.Key != SharedProjects.EntityFramework
                && (ProjectReferenceRules.ParseModuleProject(entry.Key) is not (_, var layer) || layer != "Infrastructure"))
            .Select(entry => $"{entry.Key}: only module Infrastructure projects and {Api} may reference EF Core or Npgsql packages, besides {SharedProjects.EntityFramework}"),
    ];

    public static IReadOnlyList<string> AbstractionsViolations(IReadOnlyDictionary<string, IReadOnlyCollection<string>> packagesByProject) =>
    [
        .. packagesByProject
            .Where(entry => entry.Key == SharedProjects.Abstractions && entry.Value.Count > 0)
            .Select(entry => $"{entry.Key}: may not reference any package, found {string.Join(", ", entry.Value)}"),
    ];

    public static IReadOnlyList<string> TokenPackageViolations(IReadOnlyDictionary<string, IReadOnlyCollection<string>> packagesByProject) =>
    [
        .. packagesByProject
            .Where(entry => entry.Value.Any(IsTokenPackage))
            .Where(entry => entry.Key != IdentityInfrastructure)
            .Select(entry => $"{entry.Key}: only {IdentityInfrastructure} may reference JWT or IdentityModel packages"),
    ];

    public static bool IsTokenPackage(string package) =>
        TokenPackagePrefixes.Any(prefix => package.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    public static bool IsDataAccessPackage(string package) =>
        DataAccessPackagePrefixes.Any(prefix => package.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
}
