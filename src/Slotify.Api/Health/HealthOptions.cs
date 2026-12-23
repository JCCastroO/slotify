namespace Slotify.Api.Health;

internal sealed class HealthOptions
{
    public const string SectionName = "Health";

    public int? InternalPort { get; set; }
}
