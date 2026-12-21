using Slotify.Catalog.Infrastructure;

namespace Slotify.Catalog.Tests;

public class TimeZoneSelfCheckTests
{
    [Fact]
    public void The_required_zones_resolve_on_this_host()
    {
        TimeZoneSelfCheck.Run();
    }

    [Fact]
    public void A_zone_that_does_not_resolve_fails_with_a_clear_message()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => TimeZoneSelfCheck.Run(["UTC", "Mars/Olympus_Mons", "E. South America Standard Time"]));

        Assert.Contains("Mars/Olympus_Mons", error.Message);
        Assert.Contains("E. South America Standard Time", error.Message);
        Assert.Contains("tzdata", error.Message);
        Assert.DoesNotContain("UTC,", error.Message);
    }
}
