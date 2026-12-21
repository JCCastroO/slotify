using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Slotify.Identity.Application;
using Slotify.Identity.Infrastructure;

namespace Slotify.Identity.Tests;

public class SignInAttemptLimiterTests
{
    private readonly ControllableClock clock = new(new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly CapturingLoggerProvider logs = new();

    private SignInAttemptLimiter Create(int maxTrackedKeys = 1_000, int maxFailedAttempts = 5) => new(
        Options.Create(new SignInBlockOptions { MaxTrackedKeys = maxTrackedKeys, MaxFailedAttempts = maxFailedAttempts }),
        clock,
        LoggerFactory.Create(builder => builder.AddProvider(logs)).CreateLogger<SignInAttemptLimiter>());

    private static ValueTask<SignInAttempt> Start(SignInAttemptLimiter limiter, int key) =>
        limiter.StartAsync($"user{key}@example.com", "203.0.113.1", default);

    [Fact]
    public async Task Expired_keys_are_removed()
    {
        var limiter = Create();
        for (var i = 0; i < 10; i++)
        {
            await Start(limiter, i);
        }

        Assert.Equal(10, limiter.TrackedKeys);

        clock.Now += TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(1);
        await Start(limiter, 100);

        Assert.Equal(1, limiter.TrackedKeys);
    }

    [Fact]
    public async Task Keys_are_not_removed_before_their_window_ends()
    {
        var limiter = Create();
        await Start(limiter, 1);
        clock.Now += TimeSpan.FromMinutes(14);

        await Start(limiter, 2);
        clock.Now += TimeSpan.FromMinutes(2);
        await Start(limiter, 3);

        Assert.Equal(2, limiter.TrackedKeys);
    }

    [Fact]
    public async Task Clearing_removes_the_key()
    {
        var limiter = Create();
        await Start(limiter, 1);

        await limiter.ClearAsync("user1@example.com", "203.0.113.1", default);

        Assert.Equal(0, limiter.TrackedKeys);
    }

    [Fact]
    public async Task When_the_store_is_full_new_keys_are_allowed_untracked()
    {
        var limiter = Create(maxTrackedKeys: 1_000);
        for (var i = 0; i < 1_000; i++)
        {
            await Start(limiter, i);
        }

        for (var i = 0; i < 20; i++)
        {
            Assert.True((await limiter.StartAsync("new@example.com", "203.0.113.1", default)).Allowed);
        }

        Assert.Equal(1_000, limiter.TrackedKeys);
    }

    [Fact]
    public async Task Tracked_keys_are_still_blocked_when_the_store_is_full()
    {
        var limiter = Create(maxTrackedKeys: 1_000);
        for (var i = 0; i < 1_000; i++)
        {
            await Start(limiter, i);
        }

        for (var i = 0; i < 4; i++)
        {
            await Start(limiter, 0);
        }

        Assert.False((await Start(limiter, 0)).Allowed);
    }

    [Fact]
    public async Task A_full_store_logs_a_warning_at_most_once_a_minute_without_keys()
    {
        var limiter = Create(maxTrackedKeys: 1_000);
        for (var i = 0; i < 1_000; i++)
        {
            await Start(limiter, i);
        }

        for (var i = 0; i < 50; i++)
        {
            await limiter.StartAsync($"extra{i}@example.com", "203.0.113.1", default);
        }

        Assert.Single(Warnings());

        clock.Now += TimeSpan.FromSeconds(30);
        await limiter.StartAsync("extra@example.com", "203.0.113.1", default);
        Assert.Single(Warnings());

        clock.Now += TimeSpan.FromSeconds(31);
        await limiter.StartAsync("extra@example.com", "203.0.113.1", default);
        Assert.Equal(2, Warnings().Length);
        Assert.DoesNotContain("example.com", logs.All());
        Assert.DoesNotContain("203.0.113.1", logs.All());
    }

    [Fact]
    public async Task A_full_store_with_no_expired_keys_does_not_scan_for_each_new_key()
    {
        var limiter = Create(maxTrackedKeys: 1_000);
        for (var i = 0; i < 1_000; i++)
        {
            await Start(limiter, i);
        }

        for (var i = 0; i < 500; i++)
        {
            await limiter.StartAsync($"extra{i}@example.com", "203.0.113.1", default);
        }

        Assert.Equal(0, limiter.ExpiryChecks);
        Assert.Equal(1_000, limiter.TrackedKeys);
    }

    [Fact]
    public async Task Keys_expiring_one_by_one_cost_one_check_each_and_make_room_in_order()
    {
        var limiter = Create(maxTrackedKeys: 1_000);
        for (var i = 0; i < 1_000; i++)
        {
            await Start(limiter, i);
            clock.Now += TimeSpan.FromSeconds(1);
        }

        for (var i = 0; i < 100; i++)
        {
            await limiter.StartAsync($"extra{i}@example.com", "203.0.113.1", default);
        }

        Assert.Equal(101, limiter.ExpiryChecks);
        Assert.Equal(999, limiter.TrackedKeys);
    }

    [Fact]
    public async Task Clearing_and_re_adding_keys_keeps_the_expiry_queue_bounded()
    {
        var limiter = Create(maxTrackedKeys: 1_000);
        for (var i = 0; i < 20_000; i++)
        {
            await Start(limiter, i % 10);
            await limiter.ClearAsync($"user{i % 10}@example.com", "203.0.113.1", default);
        }

        Assert.True(limiter.QueuedExpiries <= 2_000);
        await Start(limiter, 1);
        Assert.Equal(1, limiter.TrackedKeys);
    }

    [Fact]
    public async Task A_cleared_and_re_added_key_expires_with_its_new_window()
    {
        var limiter = Create();
        await Start(limiter, 1);
        await limiter.ClearAsync("user1@example.com", "203.0.113.1", default);
        clock.Now += TimeSpan.FromMinutes(10);
        await Start(limiter, 1);

        clock.Now += TimeSpan.FromMinutes(6);
        await Start(limiter, 2);

        Assert.Equal(2, limiter.TrackedKeys);
        Assert.Equal(1, limiter.ExpiryChecks);
    }

    [Fact]
    public async Task A_full_store_of_expired_keys_makes_room_for_new_keys()
    {
        var limiter = Create(maxTrackedKeys: 1_000);
        for (var i = 0; i < 1_000; i++)
        {
            await Start(limiter, i);
        }

        clock.Now += TimeSpan.FromMinutes(16);
        await Start(limiter, 5_000);

        Assert.Equal(1, limiter.TrackedKeys);
        Assert.Empty(Warnings());
    }

    [Fact]
    public async Task The_block_applies_after_the_configured_number_of_attempts()
    {
        var limiter = Create(maxFailedAttempts: 3);

        for (var i = 0; i < 3; i++)
        {
            Assert.True((await Start(limiter, 1)).Allowed);
        }

        var refused = await Start(limiter, 1);
        Assert.False(refused.Allowed);
        Assert.Equal(TimeSpan.FromMinutes(15), refused.RetryAfter);
    }

    [Fact]
    public async Task Different_emails_and_clients_use_different_keys()
    {
        var limiter = Create(maxFailedAttempts: 3);
        for (var i = 0; i < 3; i++)
        {
            await limiter.StartAsync("a@example.com", "10.0.0.1", default);
        }

        Assert.False((await limiter.StartAsync("a@example.com", "10.0.0.1", default)).Allowed);
        Assert.True((await limiter.StartAsync("a@example.com", "10.0.0.2", default)).Allowed);
        Assert.True((await limiter.StartAsync("b@example.com", "10.0.0.1", default)).Allowed);
    }

    [Fact]
    public void Defaults_are_five_attempts_in_fifteen_minutes_and_100000_keys()
    {
        var options = new SignInBlockOptions();

        Assert.Equal(5, options.MaxFailedAttempts);
        Assert.Equal(TimeSpan.FromMinutes(15), options.Window);
        Assert.Equal(100_000, options.MaxTrackedKeys);
    }

    [Theory]
    [InlineData("MaxFailedAttempts", "2")]
    [InlineData("MaxFailedAttempts", "101")]
    [InlineData("MaxFailedAttempts", "many")]
    [InlineData("Window", "00:00:59")]
    [InlineData("Window", "1.00:00:01")]
    [InlineData("Window", "soon")]
    [InlineData("MaxTrackedKeys", "999")]
    [InlineData("MaxTrackedKeys", "1000001")]
    [InlineData("MaxTrackedKeys", "-1")]
    public void Api_fails_at_startup_for_an_invalid_value(string property, string value)
    {
        var key = $"Identity:SignInBlock:{property}";
        using var factory = ApiFactory.Create(Environments.Production).WithWebHostBuilder(builder => builder.UseSetting(key, value));

        var failure = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(key, Flatten(failure));
    }

    [Theory]
    [InlineData("MaxFailedAttempts", "3")]
    [InlineData("MaxFailedAttempts", "100")]
    [InlineData("Window", "00:01:00")]
    [InlineData("Window", "1.00:00:00")]
    [InlineData("MaxTrackedKeys", "1000")]
    [InlineData("MaxTrackedKeys", "1000000")]
    public void Api_starts_with_the_bounds_and_reads_the_value(string property, string value)
    {
        using var factory = ApiFactory.Create(Environments.Production)
            .WithWebHostBuilder(builder => builder.UseSetting($"Identity:SignInBlock:{property}", value));

        using var client = factory.CreateClient();

        var options = factory.Services.GetRequiredService<IOptions<SignInBlockOptions>>().Value;
        Assert.Equal(value, property switch
        {
            "MaxFailedAttempts" => options.MaxFailedAttempts.ToString(),
            "Window" => options.Window.ToString("c"),
            _ => options.MaxTrackedKeys.ToString(),
        });
    }

    [Fact]
    public void Api_defaults_are_five_attempts_fifteen_minutes_and_100000_keys()
    {
        using var factory = ApiFactory.Create(Environments.Production);
        using var client = factory.CreateClient();

        var options = factory.Services.GetRequiredService<IOptions<SignInBlockOptions>>().Value;

        Assert.Equal(5, options.MaxFailedAttempts);
        Assert.Equal(TimeSpan.FromMinutes(15), options.Window);
        Assert.Equal(100_000, options.MaxTrackedKeys);
    }

    private string[] Warnings() => logs.All().Split('\n').Where(line => line.StartsWith("Warning")).ToArray();

    private static string Flatten(Exception failure)
    {
        var messages = new List<string>();
        for (Exception? current = failure; current is not null; current = current.InnerException)
        {
            messages.Add(current.Message);
        }

        return string.Join('\n', messages);
    }
}
