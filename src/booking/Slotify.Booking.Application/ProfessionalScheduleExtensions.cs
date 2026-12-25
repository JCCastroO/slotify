using Slotify.Booking.Domain;
using Slotify.Catalog.Contracts;

namespace Slotify.Booking.Application;

internal static class ProfessionalScheduleExtensions
{
    public static ProfessionalDay ToDay(this ProfessionalSchedule professional, DateOnly date) =>
        new(
            professional.Id,
            professional.WorkingIntervals
                .Where(interval => interval.Day == date.DayOfWeek)
                .Select(interval => new Domain.WorkingInterval(interval.Start, interval.End))
                .ToArray(),
            professional.DaysOff.Any(off => off.Start <= date && date <= off.End));
}
