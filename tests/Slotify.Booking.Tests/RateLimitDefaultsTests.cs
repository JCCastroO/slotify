using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Slotify.Api.RateLimiting;

namespace Slotify.Booking.Tests;

public class RateLimitDefaultsTests
{
    [Fact]
    public void Defaults_are_10_registrations_per_10_minutes_20_sign_ins_and_300_pix_webhooks_per_minute()
    {
        using var factory = ApiFactory.Create(Environments.Production);
        using var client = factory.CreateClient();

        var options = factory.Services.GetRequiredService<IOptions<RateLimitingOptions>>().Value;

        Assert.Equal(10, options.Register.PermitLimit);
        Assert.Equal(TimeSpan.FromMinutes(10), options.Register.Window);
        Assert.Equal(20, options.SignIn.PermitLimit);
        Assert.Equal(TimeSpan.FromMinutes(1), options.SignIn.Window);
        Assert.Equal(300, options.PixWebhook.PermitLimit);
        Assert.Equal(TimeSpan.FromMinutes(1), options.PixWebhook.Window);
    }
}
