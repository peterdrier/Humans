using NodaTime;

namespace Humans.Finance.Domain;

/// <summary>One day's total of the cash accounts' differences between Holded and their source, for the chart on
/// <c>/Finance/ToDo</c>. One row per org-zone day; recording the same day again overwrites it.</summary>
internal sealed class DailyAccountDifference
{
    public LocalDate Date { get; init; }
    public decimal Difference { get; set; }
    public Instant RecordedAt { get; set; }
}
