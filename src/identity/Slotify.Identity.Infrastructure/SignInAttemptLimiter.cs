using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Slotify.Identity.Application;

namespace Slotify.Identity.Infrastructure;

internal sealed class SignInAttemptLimiter(
    IOptions<SignInBlockOptions> options,
    TimeProvider time,
    ILogger<SignInAttemptLimiter> logger) : ISignInAttemptLimiter
{
    private static readonly TimeSpan FullWarningInterval = TimeSpan.FromMinutes(1);

    private readonly SignInBlockOptions settings = options.Value;

    private readonly Lock gate = new();

    private readonly Dictionary<string, Entry> entries = [];

    private readonly Queue<(string Key, DateTimeOffset WindowEnd)> expiryOrder = [];

    private DateTimeOffset lastFullWarning = DateTimeOffset.MinValue;

    public int TrackedKeys
    {
        get
        {
            lock (gate)
            {
                return entries.Count;
            }
        }
    }

    public long ExpiryChecks { get; private set; }

    public int QueuedExpiries
    {
        get
        {
            lock (gate)
            {
                return expiryOrder.Count;
            }
        }
    }

    public ValueTask<SignInAttempt> StartAsync(string email, string clientKey, CancellationToken cancellationToken)
    {
        var key = KeyOf(email, clientKey);
        var now = time.GetUtcNow();
        var full = false;
        SignInAttempt attempt;

        lock (gate)
        {
            RemoveExpired(now);

            if (entries.TryGetValue(key, out var entry) && entry.WindowEnd <= now)
            {
                entries.Remove(key);
                entry = default;
            }

            if (entry.Count > 0)
            {
                if (entry.Count >= settings.MaxFailedAttempts)
                {
                    attempt = SignInAttempt.Refused(entry.WindowEnd - now);
                }
                else
                {
                    entries[key] = entry with { Count = entry.Count + 1 };
                    attempt = SignInAttempt.Permitted;
                }
            }
            else if (entries.Count >= settings.MaxTrackedKeys)
            {
                full = now - lastFullWarning >= FullWarningInterval;
                if (full)
                {
                    lastFullWarning = now;
                }

                attempt = SignInAttempt.Permitted;
            }
            else
            {
                Track(key, now + settings.Window);
                attempt = SignInAttempt.Permitted;
            }
        }

        if (full)
        {
            logger.LogWarning(
                "The sign-in attempt store is full ({MaxTrackedKeys} keys); new keys are allowed without being tracked",
                settings.MaxTrackedKeys);
        }

        return ValueTask.FromResult(attempt);
    }

    public ValueTask ClearAsync(string email, string clientKey, CancellationToken cancellationToken)
    {
        var key = KeyOf(email, clientKey);
        lock (gate)
        {
            entries.Remove(key);
        }

        return ValueTask.CompletedTask;
    }

    private void Track(string key, DateTimeOffset windowEnd)
    {
        entries[key] = new Entry(1, windowEnd);
        expiryOrder.Enqueue((key, windowEnd));

        if (expiryOrder.Count > 2 * settings.MaxTrackedKeys)
        {
            RebuildExpiryOrder();
        }
    }

    private void RebuildExpiryOrder()
    {
        var live = entries.OrderBy(pair => pair.Value.WindowEnd).Select(pair => (pair.Key, pair.Value.WindowEnd)).ToList();
        expiryOrder.Clear();
        foreach (var item in live)
        {
            expiryOrder.Enqueue(item);
        }
    }

    private void RemoveExpired(DateTimeOffset now)
    {
        while (expiryOrder.TryPeek(out var next) && next.WindowEnd <= now)
        {
            expiryOrder.Dequeue();
            ExpiryChecks++;
            if (entries.TryGetValue(next.Key, out var entry) && entry.WindowEnd == next.WindowEnd)
            {
                entries.Remove(next.Key);
            }
        }
    }

    private static string KeyOf(string email, string clientKey) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(email + '\n' + clientKey)));

    private readonly record struct Entry(int Count, DateTimeOffset WindowEnd);
}
