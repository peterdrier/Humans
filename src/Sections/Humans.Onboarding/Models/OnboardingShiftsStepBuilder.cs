using Humans.Settings.Contracts;
using Humans.Shifts.Contracts;

namespace Humans.Onboarding.Models;

/// <summary>Stats come from the event's full list; only the display is filtered to the selected pill.</summary>
internal static class OnboardingShiftsStepBuilder
{
    internal const string PriorityCritical = "critical";
    internal const string PriorityImportant = "important";
    internal const string PriorityAll = "all";

    internal static ShiftsStepViewModel Build(
        EventSettingsInfo eventSettings,
        IReadOnlyList<UrgentShiftInfo> allShifts,
        Guid viewerUserId,
        string selectedPriority)
    {
        var normalizedPriority = NormalizePriority(selectedPriority);
        var critical = allShifts.Where(u => u.Rota.Priority == ShiftPriority.Essential).ToList();
        var hasAnyCritical = critical.Count > 0;
        int? criticalFilledPercent = null;
        if (hasAnyCritical)
        {
            var totalSlots = critical.Sum(u => u.Shift.MaxVolunteers);
            var confirmed = critical.Sum(u => u.ConfirmedCount);
            criticalFilledPercent = totalSlots > 0
                ? (int)Math.Round(100.0 * confirmed / totalSlots)
                : 0;
        }

        var important = allShifts.Where(u => u.Rota.Priority == ShiftPriority.Important).ToList();
        var importantOpenCount = important.Count(u => u.RemainingSlots > 0);
        var earlyEntry = allShifts.Where(s => s.Shift.IsEarlyEntry).ToList();

        return new ShiftsStepViewModel
        {
            SelectedPriority = normalizedPriority,
            CriticalFilledPercent = criticalFilledPercent,
            HasAnyCritical = hasAnyCritical,
            ImportantOpenCount = importantOpenCount,
            HasAnyImportant = important.Count > 0,
            EventSettings = eventSettings,
            Shifts = FilterByPriority(allShifts, normalizedPriority).ToList(),
            ViewerUserId = viewerUserId,
            EarlyEntrySignupsClosed = earlyEntry.Count > 0 && earlyEntry.All(s => s.EarlyEntrySignupsClosed),
        };
    }

    internal static ShiftsStepViewModel BuildEmpty(string selectedPriority) =>
        new()
        {
            SelectedPriority = NormalizePriority(selectedPriority),
            EventSettings = null,
        };

    internal static string NormalizePriority(string? value) =>
        value switch
        {
            PriorityImportant => PriorityImportant,
            PriorityAll => PriorityAll,
            _ => PriorityCritical,
        };

    private static IEnumerable<UrgentShiftInfo> FilterByPriority(
        IReadOnlyList<UrgentShiftInfo> all, string normalizedPriority) =>
        normalizedPriority switch
        {
            PriorityCritical => all.Where(u => u.Rota.Priority == ShiftPriority.Essential),
            PriorityImportant => all.Where(u => u.Rota.Priority == ShiftPriority.Important),
            _ => all,
        };

}
