using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Infrastructure;

internal static class TimeZoneSelfCheck
{
    private static readonly string[] RequiredZones = ["UTC", "America/Sao_Paulo"];

    public static void Run() => Run(RequiredZones);

    public static void Run(IEnumerable<string> zoneIds)
    {
        var failed = zoneIds.Where(id => !BusinessTimeZone.Create(id).IsSuccess).ToArray();
        if (failed.Length > 0)
        {
            throw new InvalidOperationException(
                $"Catalog startup check failed: the time zones {string.Join(", ", failed)} do not resolve as IANA ids. " +
                "The host is probably missing tzdata or ICU, or runs with InvariantGlobalization enabled.");
        }
    }
}
