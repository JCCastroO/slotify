using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore;
using Slotify.Payments.Application;
using Slotify.Payments.Domain;
using Slotify.Payments.Infrastructure.Persistence;

namespace Slotify.Payments.Infrastructure;

public static class PaymentsModule
{
    public const string ConnectionName = "slotify";

    public static IHostApplicationBuilder AddPaymentsModule(this IHostApplicationBuilder builder)
    {
        builder.Services.AddPaymentsApplication();

        builder.Services.AddSingleton<IValidateOptions<PaymentsWebhookOptions>, PaymentsWebhookOptionsValidator>();
        builder.Services.AddOptions<PaymentsWebhookOptions>()
            .BindConfiguration(PaymentsWebhookOptions.SectionName)
            .ValidateOnStart();
        builder.Services.AddSingleton(services =>
            new PixWebhookKey(services.GetRequiredService<IOptions<PaymentsWebhookOptions>>().Value.SigningSecret!));

        builder.Services.AddDbContext<PaymentsDbContext>((services, options) =>
            options.UsePaymentsNpgsql(services.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionName)));
        builder.EnrichNpgsqlDbContext<PaymentsDbContext>(settings => settings.DisableRetry = true);

        builder.Services.AddScoped<IChargeRepository, ChargeRepository>();
        builder.Services.AddScoped<IWebhookEvents, WebhookEvents>();
        builder.Services.AddScoped<IPaymentsUnitOfWork>(services => services.GetRequiredService<PaymentsDbContext>());
        builder.Services.AddScoped<IPaymentsTransactions>(services => services.GetRequiredService<PaymentsDbContext>());
        builder.Services.AddOutboxWriter();
        builder.Services.AddScoped<IPaymentsOutbox, PaymentsOutbox>();
        builder.Services.AddOutboxDispatcher<PaymentsOutboxTransactions>("Payments", PaymentsDbContext.Schema);
        builder.Services.AddInbox<PaymentsDbContext>("Payments", PaymentsDbContext.Schema);
        builder.Services.AddScoped<IPaymentsInbox, PaymentsInbox>();

        return builder;
    }

    public static async Task MigratePaymentsModuleAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
        await context.Database.MigrateAsync(cancellationToken);
    }
}
