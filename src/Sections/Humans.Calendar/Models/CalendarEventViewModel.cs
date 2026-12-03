using Humans.Calendar.Services.Dtos;

namespace Humans.Calendar.Models;

internal sealed record CalendarEventViewModel(
    CalendarEventInfo Event,
    string OwningTeamName,
    IReadOnlyList<CalendarOccurrence> UpcomingOccurrences,
    string ViewerTimezoneLabel);
