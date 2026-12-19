using Microsoft.Extensions.Localization;
using Humans.Base.Extensions;
using Humans.Events.Domain;
using Humans.Events.Services.Dtos;
using NodaTime;
using NodaTime.Text;
using static Humans.Events.Helpers.EventsTimeHelpers;

namespace Humans.Events.Services;

/// <summary>All or nothing.</summary>
internal static class EventBulkImportValidator
{
    public static List<BulkImportRowError> ValidateRows(
        IReadOnlyList<BulkCsvRow> rows,
        IReadOnlyList<EventCategory> categories,
        IReadOnlyList<Event> existingEvents,
        LocalDate gateOpeningDate,
        int eventEndOffset,
        DateTimeZone timeZone,
        IStringLocalizer<EventsResource> localizer)
    {
        var errors = new List<BulkImportRowError>();
        var duplicateIds = rows
            .Where(row => row.Id.HasValue)
            .GroupBy(row => row.Id!.Value)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet();
        foreach (var row in rows)
        {
            var rowErrors = new List<string>();

            if (string.IsNullOrWhiteSpace(row.Title)) rowErrors.Add(localizer["Events_Upload_TitleRequired"].Value);
            else if (row.Title.Length > 80) rowErrors.Add(localizer["Events_Upload_TitleTooLong"].Value);

            if (string.IsNullOrWhiteSpace(row.Description)) rowErrors.Add(localizer["Events_Upload_DescriptionRequired"].Value);
            else if (row.Description.Length > 450) rowErrors.Add(localizer["Events_Upload_DescriptionTooLong"].Value);

            if (row.LocationNote?.Length > 120) rowErrors.Add(localizer["Events_Upload_LocationNoteTooLong"].Value);
            if (row.Host?.Length > 40) rowErrors.Add(localizer["Events_Upload_HostTooLong"].Value);

            ValidateCategory(row, categories, rowErrors, localizer);

            ValidateSchedule(row, timeZone, rowErrors, localizer);

            if (row.PriorityRank is { } rank && (rank < 1 || rank > 100))
                rowErrors.Add(localizer["Events_Upload_PriorityRange"].Value);

            if (row.IsRecurring && !string.IsNullOrWhiteSpace(row.RecurrenceDays))
            {
                if (!EventRecurrenceDays.HasOnlyDisplayDays(row.RecurrenceDays))
                    rowErrors.Add(localizer["Events_Upload_RecurrenceDays"].Value);
                else if (EventRecurrenceDays.DisplayDaysToOffsets(row.RecurrenceDays, gateOpeningDate, eventEndOffset) is null)
                {
                    var existing = row.Id is { } id ? existingEvents.FirstOrDefault(e => e.Id == id) : null;
                    // Unchanged weekdays retain authored offsets instead of converting them again.
                    var unchanged = existing is { IsRecurring: true }
                        && EventRecurrenceDays.SameDays(
                            EventRecurrenceDays.OffsetsToDisplayDays(existing.RecurrenceDays ?? string.Empty, gateOpeningDate),
                            row.RecurrenceDays);
                    if (!unchanged)
                        rowErrors.Add(localizer["Events_RecurrenceDaysInvalid"].Value);
                }
            }

            ValidateExistingEvent(row, existingEvents, duplicateIds, rowErrors, localizer);

            if (rowErrors.Count > 0)
                errors.Add(new BulkImportRowError(row.RowNumber, row.Title, rowErrors));
        }
        return errors;
    }

    private static void ValidateSchedule(
        BulkCsvRow row, DateTimeZone timeZone, List<string> errors,
        IStringLocalizer<EventsResource> localizer)
    {
        var date = LocalDatePattern.Iso.Parse(row.Date);
        var time = DateFormattingExtensions.TimeOfDayPattern.Parse(row.StartTime);
        if (string.IsNullOrWhiteSpace(row.Date)) errors.Add(localizer["Events_Upload_DateRequired"].Value);
        else if (!date.Success)
            errors.Add(localizer["Events_Upload_DateFormat"].Value);

        if (string.IsNullOrWhiteSpace(row.StartTime)) errors.Add(localizer["Events_Upload_StartTimeRequired"].Value);
        else if (!time.Success)
            errors.Add(localizer["Events_Upload_StartTimeFormat"].Value);

        if (row.DurationMinutes is < 15 or > 480)
            errors.Add(localizer["Events_Upload_DurationRange"].Value);
        else if (row.DurationMinutes % 15 != 0)
            errors.Add(localizer["Events_Upload_DurationIncrement"].Value);

        if (date.Success && time.Success && row.DurationMinutes is >= 15 and <= 480
            && !CanDisplaySchedule(date.Value + time.Value, row.DurationMinutes, timeZone))
            errors.Add(localizer["Events_Upload_DateRange"].Value);
    }

    private static void ValidateCategory(
        BulkCsvRow row, IReadOnlyList<EventCategory> categories, List<string> errors,
        IStringLocalizer<EventsResource> localizer)
    {
        if (string.IsNullOrWhiteSpace(row.Category))
        {
            errors.Add(localizer["Events_Upload_CategoryRequired"].Value);
            return;
        }

        var matchingCategories = categories
            .Where(category => string.Equals(category.Name, row.Category, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matchingCategories.Count == 0)
            errors.Add(localizer["Events_Upload_CategoryInvalid", row.Category].Value);
        else if (matchingCategories.Count > 1)
            errors.Add(localizer["Events_Upload_CategoryAmbiguous", row.Category].Value);
    }

    private static void ValidateExistingEvent(
        BulkCsvRow row, IReadOnlyList<Event> existingEvents, HashSet<Guid> duplicateIds, List<string> errors,
        IStringLocalizer<EventsResource> localizer)
    {
        if (!row.Id.HasValue) return;

        if (duplicateIds.Contains(row.Id.Value))
            errors.Add(localizer["Events_Upload_DuplicateEventId", row.Id.Value].Value);
        else if (existingEvents.FirstOrDefault(eventRow => eventRow.Id == row.Id.Value) is not { } existing)
            errors.Add(localizer["Events_Upload_EventNotFound", row.Id.Value].Value);
        else if (existing.Status == EventStatus.Withdrawn)
            errors.Add(localizer["Events_Upload_WithdrawnEventCannotUpdate"].Value);
    }
}
