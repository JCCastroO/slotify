using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Slotify.Booking.Application;
using Slotify.Booking.Infrastructure;
using Slotify.ServiceDefaults.Cleanup;

namespace Slotify.Booking.Tests;

public class CleanupOptionsTests
{
    private static IHost Build(string key, string value)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { [key] = value });
        builder.AddBookingModule();
        return builder.Build();
    }

    [Theory]
    [InlineData("Booking:IdempotencyKeyCleanup:BatchSize", "0")]
    [InlineData("Booking:IdempotencyKeyCleanup:BatchSize", "-5")]
    [InlineData("Booking:IdempotencyKeyCleanup:Retention", "00:00:00")]
    [InlineData("Booking:IdempotencyKeyCleanup:Retention", "-01:00:00")]
    public void Invalid_booking_cleanup_options_fail_validation(string key, string value)
    {
        using var host = Build(key, value);

        Assert.Throws<OptionsValidationException>(() => host.Services.GetRequiredService<IdempotencyKeyCleanupOptions>());
    }

    [Theory]
    [InlineData("00:00:00")]
    [InlineData("-01:00:00")]
    public void Non_positive_cleanup_interval_fails_validation(string value)
    {
        using var host = Build("Cleanup:Interval", value);

        Assert.Throws<OptionsValidationException>(() => host.Services.GetRequiredService<IOptions<CleanupOptions>>().Value);
    }

    [Fact]
    public async Task Invalid_options_fail_the_host_start()
    {
        using var host = Build("Booking:IdempotencyKeyCleanup:BatchSize", "0");

        await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
    }

    [Fact]
    public void Defaults_are_valid()
    {
        Assert.True(new IdempotencyKeyCleanupOptions().IsValid);
        Assert.True(new CleanupOptions().IsValid);
    }

    [Fact]
    public async Task Loop_ends_when_a_batch_deletes_nothing_even_with_a_zero_batch_size()
    {
        var keys = new ZeroKeys();
        var meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>();
        var cleanup = new IdempotencyKeyCleanup(keys, new IdempotencyKeyCleanupOptions { BatchSize = 0 }, new BookingMetrics(meterFactory));

        var total = await cleanup.RunAsync(DateTimeOffset.UnixEpoch, default).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, total);
        Assert.Equal(1, keys.Calls);
    }

    private sealed class ZeroKeys : IIdempotencyKeys
    {
        public int Calls { get; private set; }

        public Task<bool> TryInsertAsync(Guid clientId, string key, byte[] requestHash, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IdempotencyEntry?> GetAsync(Guid clientId, string key, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SaveResponseAsync(Guid clientId, string key, CreatedBooking response, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> DeleteCreatedBeforeAsync(DateTimeOffset cutoff, int batchSize, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(0);
        }
    }
}
