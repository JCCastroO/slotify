using OperationResult;

namespace Slotify.Catalog.Domain;

public sealed record ServiceDuration
{
    public const int MinMinutes = 5;
    public const int MaxMinutes = 480;
    public const int StepMinutes = 5;

    private ServiceDuration(int minutes) => Minutes = minutes;

    public int Minutes { get; }

    public static Result<ServiceDuration> Create(int minutes) =>
        minutes is >= MinMinutes and <= MaxMinutes && minutes % StepMinutes == 0
            ? Result.Success(new ServiceDuration(minutes))
            : Result.Error<ServiceDuration>(CatalogErrors.ServiceInvalid(
                new Dictionary<string, string[]> { ["durationMinutes"] = [CatalogErrors.DurationMessage] }));
}
