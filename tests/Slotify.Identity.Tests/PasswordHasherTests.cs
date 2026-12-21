using System.Buffers.Binary;
using Microsoft.AspNetCore.Identity;
using Slotify.Identity.Infrastructure;

namespace Slotify.Identity.Tests;

public class PasswordHasherTests
{
    private const string Password = "Tr0ub4dor&3-horse";

    [Fact]
    public void Hash_is_format_v3_with_hmac_sha512_210000_iterations_a_16_byte_salt_and_a_32_byte_subkey()
    {
        var hash = Convert.FromBase64String(new PasswordHasher().Hash(Password));

        Assert.Equal(1 + 4 + 4 + 4 + 16 + 32, hash.Length);
        Assert.Equal(0x01, hash[0]);
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32BigEndian(hash.AsSpan(1)));
        Assert.Equal(210_000u, BinaryPrimitives.ReadUInt32BigEndian(hash.AsSpan(5)));
        Assert.Equal(16u, BinaryPrimitives.ReadUInt32BigEndian(hash.AsSpan(9)));
    }

    [Fact]
    public void Hash_is_not_the_password_and_verifies_with_the_framework_hasher()
    {
        var hash = new PasswordHasher().Hash(Password);

        Assert.DoesNotContain(Password, hash);
        var framework = new PasswordHasher<object>();
        Assert.Equal(PasswordVerificationResult.Success, framework.VerifyHashedPassword(new object(), hash, Password));
        Assert.Equal(PasswordVerificationResult.Failed, framework.VerifyHashedPassword(new object(), hash, Password + "x"));
    }

    [Fact]
    public void Same_password_gives_different_hashes()
    {
        var hasher = new PasswordHasher();

        Assert.NotEqual(hasher.Hash(Password), hasher.Hash(Password));
    }
}
