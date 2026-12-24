using NetArchTest.Rules;

namespace Slotify.Architecture.Tests;

public class CatalogCurrentUserTests
{
    [Theory]
    [InlineData("Domain")]
    [InlineData("Application")]
    [InlineData("Infrastructure")]
    [InlineData("Contracts")]
    public void Only_the_api_reads_the_current_user_for_catalog(string layer)
    {
        var catalog = Types.InAssembly(Modules.LoadAssembly("Catalog", layer));

        var result = catalog.ShouldNot().HaveDependencyOn("Slotify.Identity.Contracts.ICurrentUser").GetResult();

        Assert.True(result.IsSuccessful, $"Slotify.Catalog.{layer} reads ICurrentUser: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    private static readonly IReadOnlyDictionary<string, string> PublicReadEndpoints = new Dictionary<string, string>
    {
        ["CatalogOfferedServicesEndpoint"] = "public read for any signed-in user, ADR 0015 section 4 (exception 1)",
    };

    [Fact]
    public void The_api_catalog_endpoints_do_read_the_current_user()
    {
        var api = Types.InAssembly(typeof(Slotify.Api.Errors.ResultHttpExtensions).Assembly)
            .That().HaveNameStartingWith("Catalog").And().HaveNameEndingWith("Endpoint")
            .And().DoNotHaveName(PublicReadEndpoints.Keys.ToArray());

        var result = api.Should().HaveDependencyOn("Slotify.Identity.Contracts.ICurrentUser").GetResult();

        Assert.NotEmpty(api.GetTypes());
        Assert.True(result.IsSuccessful, $"Catalog endpoints without ICurrentUser: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void The_public_read_exception_list_names_only_existing_endpoints_that_do_not_read_the_current_user()
    {
        var assembly = typeof(Slotify.Api.Errors.ResultHttpExtensions).Assembly;
        var names = Types.InAssembly(assembly).That().HaveNameEndingWith("Endpoint").GetTypes().Select(type => type.Name).ToHashSet();

        Assert.All(PublicReadEndpoints.Keys, name => Assert.Contains(name, names));
        var result = Types.InAssembly(assembly).That().HaveName(PublicReadEndpoints.Keys.ToArray())
            .ShouldNot().HaveDependencyOn("Slotify.Identity.Contracts.ICurrentUser").GetResult();
        Assert.True(result.IsSuccessful, $"Public read endpoints reading ICurrentUser: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }
}
