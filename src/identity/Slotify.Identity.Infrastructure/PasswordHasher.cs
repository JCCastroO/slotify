using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Slotify.Identity.Application;

namespace Slotify.Identity.Infrastructure;

internal sealed class PasswordHasher : Application.IPasswordHasher
{
    public const int IterationCount = 210_000;

    private static readonly object Subject = new();

    private readonly PasswordHasher<object> hasher = new(Options.Create(new PasswordHasherOptions
    {
        CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV3,
        IterationCount = IterationCount,
    }));

    public PasswordHasher() => DummyHash = Hash(Guid.NewGuid().ToString("N"));

    public string DummyHash { get; }

    public string Hash(string password) => hasher.HashPassword(Subject, password);

    public bool Verify(string passwordHash, string password)
    {
        try
        {
            return hasher.VerifyHashedPassword(Subject, passwordHash, password) != PasswordVerificationResult.Failed;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
