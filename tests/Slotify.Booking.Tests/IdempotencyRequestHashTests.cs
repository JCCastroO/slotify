using System.Security.Cryptography;
using System.Text;
using Slotify.Booking.Application;

namespace Slotify.Booking.Tests;

public class IdempotencyRequestHashTests
{
    private static readonly Guid Business = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Service = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Professional = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly DateTimeOffset StartsAt = new(2030, 5, 6, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Hash_is_stable_and_pinned()
    {
        var expected = SHA256.HashData(Encoding.UTF8.GetBytes(
            $"v1|{Business}|{Service}|{Professional}|{StartsAt.UtcTicks}"));

        var hash = IdempotencyRequestHash.Compute(Business, Service, Professional, StartsAt);

        Assert.Equal(expected, hash);
        Assert.Equal(PinnedHex, Convert.ToHexString(hash));
        Assert.Equal(hash, IdempotencyRequestHash.Compute(Business, Service, Professional, StartsAt));
    }

    [Fact]
    public void Hash_changes_when_any_field_changes()
    {
        var baseline = IdempotencyRequestHash.Compute(Business, Service, Professional, StartsAt);

        Assert.NotEqual(baseline, IdempotencyRequestHash.Compute(Guid.NewGuid(), Service, Professional, StartsAt));
        Assert.NotEqual(baseline, IdempotencyRequestHash.Compute(Business, Guid.NewGuid(), Professional, StartsAt));
        Assert.NotEqual(baseline, IdempotencyRequestHash.Compute(Business, Service, Guid.NewGuid(), StartsAt));
        Assert.NotEqual(baseline, IdempotencyRequestHash.Compute(Business, Service, Professional, StartsAt.AddTicks(1)));
    }

    [Fact]
    public void Hash_ignores_the_offset_of_the_same_instant()
    {
        var offset = StartsAt.ToOffset(TimeSpan.FromHours(-3));

        Assert.Equal(
            IdempotencyRequestHash.Compute(Business, Service, Professional, StartsAt),
            IdempotencyRequestHash.Compute(Business, Service, Professional, offset));
    }

    [Fact]
    public void Hash_swapping_ids_between_fields_differs()
    {
        Assert.NotEqual(
            IdempotencyRequestHash.Compute(Business, Service, Professional, StartsAt),
            IdempotencyRequestHash.Compute(Business, Professional, Service, StartsAt));
    }

    private const string PinnedHex = "A58B5BC1078FEFBB50D8421EF018D78ADEFB633C8F4EFBC363D88014DACC326B";
}
