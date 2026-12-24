namespace Slotify.Catalog.Domain;

public sealed record IntervalInput(string? Start, string? End);

public sealed record DayInput(int Day, IReadOnlyList<IntervalInput>? Intervals);
