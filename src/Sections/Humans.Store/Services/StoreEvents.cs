using Humans.Base.Interfaces;
using Humans.Settings.Contracts;
using Humans.Store.Data;
using NodaTime;

namespace Humans.Store.Services;

/// <summary>Resolves which event's catalog and orders a Store read or write is about.</summary>
internal sealed class StoreEvents(ISettingsService settingsService, IClock clock) : IApplicationService
{
    /// <summary>The active event; before one exists, a key of the current UTC year that matches no row.</summary>
    public StoreEventKey Current() =>
        settingsService.GetActiveEventSettings() is { } active
            ? KeyFor(active)
            : new StoreEventKey(null, clock.GetCurrentInstant().InUtc().Year);

    /// <summary>Null when the event does not exist.</summary>
    public async Task<(EventSettingsInfo Event, StoreEventKey Key)?> ForEventAsync(Guid eventSettingsId, CancellationToken ct = default)
    {
        var events = await settingsService.GetAllEventSettingsAsync(ct);
        return events.FirstOrDefault(e => e.Id == eventSettingsId) is { } evt ? (evt, KeyFor(evt)) : null;
    }

    /// <summary>The given event, or the current one when it is null or unknown; the name is null before any event exists.</summary>
    public async Task<(StoreEventKey Key, string? EventName)> SelectAsync(Guid? eventSettingsId, CancellationToken ct = default)
    {
        if (eventSettingsId is { } id && await ForEventAsync(id, ct) is { } selected)
            return (selected.Key, selected.Event.EventName);
        return (Current(), settingsService.GetActiveEventSettings()?.EventName);
    }

    /// <summary>
    /// The event an order or product belongs to: its stamped one, or the current one for a legacy <c>Year = 0</c>
    /// order. Any other row without an event id belongs to no event.
    /// </summary>
    public async Task<StoreEventKey> ForRowAsync(Guid? eventSettingsId, int year, CancellationToken ct = default)
    {
        if (eventSettingsId is not { } id)
            return year == 0 ? Current() : new StoreEventKey(null, year);

        var events = await settingsService.GetAllEventSettingsAsync(ct);
        return events.FirstOrDefault(e => e.Id == id) is { } evt
            ? KeyFor(evt)
            : new StoreEventKey(id, year);
    }

    /// <summary>Every event an admin can file products or read a summary under, newest first.</summary>
    public async Task<IReadOnlyList<EventSettingsInfo>> ListAsync(CancellationToken ct = default) =>
        [.. (await settingsService.GetAllEventSettingsAsync(ct))
            .Where(e => e.Status != EventSettingsStatus.Deleted)
            .OrderByDescending(e => e.GateOpeningDate)];

    private static StoreEventKey KeyFor(EventSettingsInfo evt) => new(evt.Id, evt.Year);
}
