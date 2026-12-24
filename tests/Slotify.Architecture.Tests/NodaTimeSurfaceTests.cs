using System.Reflection;

namespace Slotify.Architecture.Tests;

public class NodaTimeSurfaceTests
{
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    [Fact]
    public void Booking_domain_public_api_exposes_no_nodatime_type()
    {
        var violations = new List<string>();
        foreach (var type in Modules.LoadAssembly("Booking", "Domain").GetExportedTypes())
        {
            Check(type.BaseType, type.FullName!, violations);
            Check(type.GetInterfaces(), type.FullName!, violations);
            foreach (var member in type.GetMembers(Declared).Where(IsVisible))
            {
                foreach (var used in TypesOf(member))
                {
                    Check(used, $"{type.FullName}.{member.Name}", violations);
                }
            }
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Only_booking_and_catalog_domains_reference_nodatime_in_source()
    {
        var allowed = new[] { "Slotify.Booking.Domain", "Slotify.Catalog.Domain" };
        var violations = SolutionFiles.SourcePackageReferences()
            .Where(project => project.Value.Contains("NodaTime") && !allowed.Contains(project.Key))
            .Select(project => project.Key);

        Assert.Empty(violations);
        Assert.Contains("NodaTime", SolutionFiles.SourcePackageReferences()["Slotify.Booking.Domain"]);
    }

    private static bool IsVisible(MemberInfo member) => member switch
    {
        MethodBase method => method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly,
        FieldInfo field => field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly,
        PropertyInfo property => (property.GetMethod ?? property.SetMethod) is { } accessor && (accessor.IsPublic || accessor.IsFamily || accessor.IsFamilyOrAssembly),
        _ => false,
    };

    private static IEnumerable<Type> TypesOf(MemberInfo member) => member switch
    {
        MethodInfo method => method.GetParameters().Select(parameter => parameter.ParameterType).Append(method.ReturnType),
        ConstructorInfo constructor => constructor.GetParameters().Select(parameter => parameter.ParameterType),
        FieldInfo field => [field.FieldType],
        PropertyInfo property => [property.PropertyType],
        _ => [],
    };

    private static void Check(Type? type, string owner, List<string> violations)
    {
        if (type is null)
        {
            return;
        }

        if (type.Namespace?.StartsWith("NodaTime", StringComparison.Ordinal) == true)
        {
            violations.Add($"{owner} exposes {type.FullName}");
        }

        if (type.HasElementType)
        {
            Check(type.GetElementType(), owner, violations);
        }

        foreach (var argument in type.IsGenericType ? type.GetGenericArguments() : [])
        {
            Check(argument, owner, violations);
        }
    }

    private static void Check(IEnumerable<Type> types, string owner, List<string> violations)
    {
        foreach (var type in types)
        {
            Check(type, owner, violations);
        }
    }
}
