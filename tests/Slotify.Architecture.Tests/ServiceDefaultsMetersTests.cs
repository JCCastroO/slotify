namespace Slotify.Architecture.Tests;

public class ServiceDefaultsMetersTests
{
    [Theory]
    [InlineData("Slotify.Catalog")]
    [InlineData("Slotify.Booking")]
    [InlineData("Slotify.Payments")]
    public void Module_meter_is_registered_in_service_defaults(string meter)
    {
        var source = File.ReadAllText(Path.Combine(SolutionFiles.Root, "src", "Slotify.ServiceDefaults", "Extensions.cs"));

        Assert.Contains($".AddMeter(\"{meter}\")", source);
    }
}
