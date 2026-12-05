using Humans.Base.Interfaces;
using Humans.Settings.Contracts;
using Humans.Store.Data;
using NodaTime;

namespace Humans.Store.Services;

/// <summary>Resolves which event's catalog and orders a Store read or write is about.</summary>
internal sealed class StoreEvents(ISettingsService settingsService, IClock clock) : IApplicationService
{
    /// <summary>The active event; before one exists, the unstamped rows of the current UTC year.</summary>
    public async Task<StoreEventKey> CurrentAsync(CancellationToken ct = default)
    {
        if (settingsService.GetActiveEventSettings() is { } active)
            return KeyFor(await settingsService.GetAllEventSettingsAsync(ct), active);
        return new StoreEventKey(null, clock.GetCurrentInstant().InUtc().Year, OwnsUnstampedRows: true);
    }

    /// <summary>Null when the event does not exist.</summary>
    public async Task<(EventSettingsInfo Event, StoreEventKey Key)?> ForEventAsync(Guid eventSettingsId, CancellationToken ct = default)
    {
        var events = await settingsService.GetAllEventSettingsAsync(ct);
        return events.FirstOrDefault(e => e.Id == eventSettingsId) is { } evt ? (evt, KeyFor(events, evt)) : null;
    }

    /// <summary>The given event, or the current one when it is null or unknown; the name is null before any event exists.</summary>
    public async Task<(StoreEventKey Key, string? EventName)> SelectAsync(Guid? eventSettingsId, CancellationToken ct = default)
    {
        if (eventSettingsId is { } id && await ForEventAsync(id, ct) is { } selected)
            return (selected.Key, selected.Event.EventName);
        return (await CurrentAsync(ct), settingsService.GetActiveEventSettings()?.EventName);
    }

    /// <summary>
    /// The event an order or product belongs to: its stamped one, else the earliest event of its year, else the
    /// current one for a legacy <c>Year = 0</c> order.
    /// </summary>
    public async Task<StoreEventKey> ForRowAsync(Guid? eventSettingsId, int year, CancellationToken ct = default)
    {
        if (year == 0 && eventSettingsId is null)
            return await CurrentAsync(ct);

        var events = await settingsService.GetAllEventSettingsAsync(ct);
        if (eventSettingsId is { } id)
        {
            return events.FirstOrDefault(e => e.Id == id) is { } evt
                ? KeyFor(events, evt)
                : new StoreEventKey(id, year, OwnsUnstampedRows: false);
        }

        return new StoreEventKey(PickEventForYear(events, year)?.Id, year, OwnsUnstampedRows: true);
    }

    /// <summary>Every event an admin can file products or read a summary under, newest first.</summary>
    public async Task<IReadOnlyList<EventSettingsInfo>> ListAsync(CancellationToken ct = default) =>
        [.. (await settingsService.GetAllEventSettingsAsync(ct))
            .Where(e => e.Status != EventSettingsStatus.Deleted)
            .OrderByDescending(e => e.GateOpeningDate)];

    public Task<IReadOnlyList<EventSettingsInfo>> GetAllAsync(CancellationToken ct = default) =>
        settingsService.GetAllEventSettingsAsync(ct);

    private static StoreEventKey KeyFor(IReadOnlyList<EventSettingsInfo> events, EventSettingsInfo evt) =>
        new(evt.Id, evt.Year, PickEventForYear(events, evt.Year)?.Id == evt.Id);

    /// <summary>
    /// The event an unstamped row of <paramref name="year"/> belongs to: the earliest of that year by gate opening,
    /// deleted ones aside. Null when the year has no event; such rows stay unstamped.
    /// </summary>
    internal static EventSettingsInfo? PickEventForYear(IReadOnlyList<EventSettingsInfo> events, int year) =>
        events
            .Where(e => e.Year == year && e.Status != EventSettingsStatus.Deleted)
            .OrderBy(e => e.GateOpeningDate)
            .FirstOrDefault();
}
