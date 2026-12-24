namespace Slotify.Catalog.Domain;

public static class IsoDay
{
    public const int Monday = 1;
    public const int Sunday = 7;

    public static int ToIso(DayOfWeek day) => day == DayOfWeek.Sunday ? Sunday : (int)day;

    public static bool TryFromIso(int iso, out DayOfWeek day)
    {
        day = iso == Sunday ? DayOfWeek.Sunday : (DayOfWeek)iso;
        return iso is >= Monday and <= Sunday;
    }
}
