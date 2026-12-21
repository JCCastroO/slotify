using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Dotnet;
using Aspire.Hosting.Postgres;
using Slotify.AppHost;

namespace Slotify.Architecture.Tests;

public class AppHostResourceModelTests
{
    private static IDistributedApplicationBuilder CreateModel()
    {
        var builder = DistributedApplication.CreateBuilder();
        builder.AddSlotify(Path.Combine(SolutionFiles.Root, "src", "Slotify.Api", "Slotify.Api.csproj"));
        return builder;
    }

    [Fact]
    public void Model_has_a_postgres_server_with_the_slotify_database()
    {
        var model = CreateModel();

        var server = Assert.Single(model.Resources.OfType<PostgresServerResource>());
        var database = Assert.Single(model.Resources.OfType<PostgresDatabaseResource>());
        Assert.Equal("slotify", database.Name);
        Assert.Equal("slotify", database.DatabaseName);
        Assert.Same(server, database.Parent);
    }

    [Fact]
    public void Postgres_data_is_kept_in_a_named_volume()
    {
        var model = CreateModel();
        var server = Assert.Single(model.Resources.OfType<PostgresServerResource>());

        var volume = Assert.Single(
            server.Annotations.OfType<ContainerMountAnnotation>(),
            mount => mount.Type == ContainerMountType.Volume);

        Assert.Equal(SlotifyApplication.PostgresVolumeName, volume.Source);
    }

    [Fact]
    public void Postgres_password_is_a_secret_parameter_kept_in_user_secrets()
    {
        var model = CreateModel();
        var server = Assert.Single(model.Resources.OfType<PostgresServerResource>());

        var password = server.PasswordParameter;

        Assert.NotNull(password);
        Assert.True(password.Secret);
        Assert.Equal("UserSecretsParameterDefault", password.Default?.GetType().Name);
    }

    [Fact]
    public void Api_references_the_slotify_database_and_waits_for_it()
    {
        var model = CreateModel();
        var api = Assert.Single(model.Resources.OfType<DotnetProjectResource>());
        var database = Assert.Single(model.Resources.OfType<PostgresDatabaseResource>());

        Assert.Equal("api", api.Name);
        Assert.Contains(
            api.Annotations.OfType<ResourceRelationshipAnnotation>(),
            relationship => relationship.Resource == database && relationship.Type == "Reference");
        var wait = Assert.Single(
            api.Annotations.OfType<WaitAnnotation>(),
            annotation => annotation.Resource == database);
        Assert.Equal(WaitType.WaitUntilHealthy, wait.WaitType);
    }

    [Fact]
    public void Redis_and_rabbitmq_are_not_part_of_the_model()
    {
        var model = CreateModel();

        Assert.DoesNotContain(model.Resources, resource => resource is ContainerResource
            && (resource.Name.Contains("redis", StringComparison.OrdinalIgnoreCase)
                || resource.Name.Contains("rabbit", StringComparison.OrdinalIgnoreCase)));
    }
}
