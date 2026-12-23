using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Slotify.Identity.Application;
using Slotify.Identity.Contracts;
using Slotify.Identity.Domain;
using Slotify.Identity.Infrastructure.Persistence;

namespace Slotify.Identity.Infrastructure;

public static class IdentityModule
{
    public const string ConnectionName = "slotify";

    public static IHostApplicationBuilder AddIdentityModule(this IHostApplicationBuilder builder)
    {
        builder.Services.AddIdentityApplication();
        builder.Services.AddSingleton<IPasswordHasher, PasswordHasher>();

        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IValidateOptions<JwtOptions>, JwtOptionsValidator>();
        builder.Services.AddOptions<JwtOptions>()
            .BindConfiguration(JwtOptions.SectionName)
            .ValidateOnStart();
        builder.Services.AddSingleton<IValidateOptions<SignInBlockOptions>, SignInBlockOptionsValidator>();
        builder.Services.AddOptions<SignInBlockOptions>()
            .BindConfiguration(SignInBlockOptions.SectionName)
            .ValidateOnStart();
        builder.Services.AddSingleton<ISignInAttemptLimiter, SignInAttemptLimiter>();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<ICurrentUser, CurrentUser>();
        builder.Services.AddSingleton<IAccessTokenIssuer, AccessTokenIssuer>();

        builder.Services.AddSingleton<IConfigureOptions<JwtBearerOptions>, JwtBearerConfiguration>();
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();

        builder.Services.AddDbContext<IdentityDbContext>((services, options) =>
            options.UseIdentityNpgsql(services.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionName)));
        builder.EnrichNpgsqlDbContext<IdentityDbContext>();
        builder.Services.AddScoped<IUserRepository, UserRepository>();
        builder.Services.AddScoped<IIdentityUnitOfWork>(services => services.GetRequiredService<IdentityDbContext>());
        builder.Services.AddScoped<IIdentityTransactions>(services => services.GetRequiredService<IdentityDbContext>());

        return builder;
    }

    public static async Task MigrateIdentityModuleAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await context.Database.MigrateAsync(cancellationToken);
    }
}
