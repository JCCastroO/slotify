namespace Slotify.Catalog.Contracts;

public sealed record WorkingInterval(DayOfWeek Day, TimeOnly Start, TimeOnly End);
