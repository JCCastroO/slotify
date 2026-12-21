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

    [Fact]
    public void The_api_catalog_endpoints_do_read_the_current_user()
    {
        var api = Types.InAssembly(typeof(Slotify.Api.Errors.ResultHttpExtensions).Assembly)
            .That().HaveNameStartingWith("Catalog").And().HaveNameEndingWith("Endpoint");

        var result = api.Should().HaveDependencyOn("Slotify.Identity.Contracts.ICurrentUser").GetResult();

        Assert.NotEmpty(api.GetTypes());
        Assert.True(result.IsSuccessful, $"Catalog endpoints without ICurrentUser: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }
}
