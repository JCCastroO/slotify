namespace Slotify.Identity.Application;

public interface ISignInAttemptLimiter
{
    ValueTask<SignInAttempt> StartAsync(string email, string clientKey, CancellationToken cancellationToken);

    ValueTask ClearAsync(string email, string clientKey, CancellationToken cancellationToken);
}

public readonly record struct SignInAttempt(bool Allowed, TimeSpan RetryAfter)
{
    public static SignInAttempt Permitted { get; } = new(true, TimeSpan.Zero);

    public static SignInAttempt Refused(TimeSpan retryAfter) => new(false, retryAfter);
}
