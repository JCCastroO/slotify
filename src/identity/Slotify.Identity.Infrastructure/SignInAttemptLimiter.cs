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
    private static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan FullWarningInterval = TimeSpan.FromMinutes(1);

    private readonly SignInBlockOptions settings = options.Value;

    private readonly Lock gate = new();

    private readonly Dictionary<string, Entry> entries = [];

    private DateTimeOffset nextSweep = DateTimeOffset.MinValue;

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

    public ValueTask<SignInAttempt> StartAsync(string email, string clientKey, CancellationToken cancellationToken)
    {
        var key = KeyOf(email, clientKey);
        var now = time.GetUtcNow();
        var full = false;
        SignInAttempt attempt;

        lock (gate)
        {
            Sweep(now, force: false);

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
            else if (IsFull(now))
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
                entries[key] = new Entry(1, now + settings.Window);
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

    private bool IsFull(DateTimeOffset now)
    {
        if (entries.Count < settings.MaxTrackedKeys)
        {
            return false;
        }

        Sweep(now, force: true);
        return entries.Count >= settings.MaxTrackedKeys;
    }

    private void Sweep(DateTimeOffset now, bool force)
    {
        if (!force && now < nextSweep)
        {
            return;
        }

        nextSweep = now + SweepInterval;
        var expired = entries.Where(pair => pair.Value.WindowEnd <= now).Select(pair => pair.Key).ToList();
        foreach (var key in expired)
        {
            entries.Remove(key);
        }
    }

    private static string KeyOf(string email, string clientKey) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(email + '\n' + clientKey)));

    private readonly record struct Entry(int Count, DateTimeOffset WindowEnd);
}
