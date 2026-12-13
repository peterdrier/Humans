using Humans.Settings.Contracts;

namespace Humans.Settings.Services;

internal sealed record EventSettingsSaveResult(bool Succeeded, string? ErrorMessage = null);

/// <summary>
/// Adds the event-settings write, which is off the cross-section contract. Writes refuse system and anonymous
/// callers; the Admin gate is the route's.
/// </summary>
internal interface ISettingsWriteService : ISettingsService
{
    /// <summary>Every key/value row, for the cache's snapshot.</summary>
    Task<IReadOnlyDictionary<string, string>> GetAllValuesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Upserts by <see cref="EventSettingsInfo.Id"/> (blank mints a new cycle) and audits every call, even an unchanged
    /// save, naming the signed-in caller. The posted timezone is ignored: the row stores the global one.
    /// </summary>
    /// <returns>An expected refusal when dates are invalid or another row is already active.</returns>
    Task<EventSettingsSaveResult> SaveEventSettingsAsync(
        EventSettingsInfo settings, CancellationToken cancellationToken = default);

    /// <summary>Sets the global timezone and audits it, naming the signed-in caller.</summary>
    /// <returns>An expected refusal when <paramref name="timeZoneId"/> is not an IANA id.</returns>
    Task<EventSettingsSaveResult> SaveTimeZoneAsync(
        string timeZoneId, CancellationToken cancellationToken = default);

    /// <summary>Sets the app-wide retention period and audits it, naming the signed-in caller.</summary>
    /// <returns>An expected refusal when <paramref name="days"/> is below 1.</returns>
    Task<EventSettingsSaveResult> SaveRetentionDaysAsync(
        int days, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes <paramref name="eventSettingsId"/> the active event and the previously active one Inactive, in one
    /// audited step naming the signed-in caller.
    /// </summary>
    /// <returns>An expected refusal when the row is unknown or Deleted.</returns>
    Task<EventSettingsSaveResult> ActivateEventSettingsAsync(
        Guid eventSettingsId, CancellationToken cancellationToken = default);
}
