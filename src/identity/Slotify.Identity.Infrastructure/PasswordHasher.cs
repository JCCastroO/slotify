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

    public string Hash(string password) => hasher.HashPassword(Subject, password);
}
