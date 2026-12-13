using NodaTime;

namespace Humans.EarlyEntry.Models;

/// <summary>One day of early arrivals: who comes that day, and how many are on site once they have.</summary>
internal sealed record EarlyEntryArrivalDay(LocalDate Date, int Arriving, int OnSite);

internal static class EarlyEntryArrivals
{
    /// <summary>
    /// Days with at least one arrival, in date order. <c>OnSite</c> runs over every date given, so a caller
    /// that shows only part of the range must pass all dates and filter afterwards.
    /// </summary>
    public static IReadOnlyList<EarlyEntryArrivalDay> ByDay(IEnumerable<LocalDate> entryDates)
    {
        var onSite = 0;
        return
        [
            .. entryDates
                .GroupBy(d => d)
                .OrderBy(g => g.Key)
                .Select(g =>
                {
                    onSite += g.Count();
                    return new EarlyEntryArrivalDay(g.Key, g.Count(), onSite);
                }),
        ];
    }
}
