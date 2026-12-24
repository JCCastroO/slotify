namespace Slotify.Catalog.Contracts;

public sealed record ServiceSnapshot(
    Guid Id,
    string Name,
    int DurationMinutes,
    int PriceInCents,
    string Currency,
    bool IsActive);
