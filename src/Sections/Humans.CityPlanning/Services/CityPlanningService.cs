using Humans.Base.Interfaces;
using Humans.CityPlanning.Contracts;
using Humans.Audit.Contracts;
using Humans.Base.Extensions;
using Humans.Camps.Contracts;
using Humans.Containers.Contracts;
using Humans.CityPlanning.Data;
using Humans.Teams.Contracts;
using Humans.CityPlanning.Domain;
using Humans.Settings.Contracts;
using Microsoft.Extensions.Options;
using NodaTime;
using System.Globalization;
using System.Text.Json;
using Humans.Users.Contracts;

namespace Humans.CityPlanning.Services;

internal sealed class CityPlanningService(
    ICityPlanningRepository repo,
    IClock clock,
    IOptions<CityPlanningOptions> options,
    ICampService campService,
    ITeamService teamService,
    IUserService userService,
    IAuditLogService auditLog,
    ISettingsService settingsService,
    IContainerService containerService) : ICityPlanningService, ICampDeletionListener, IRetentionPeriodContributor
{
    private const long MaxGeoJsonUploadBytes = 10 * 1024 * 1024;

    public string Label => "camp polygon history entries";

    public Task<int> DeleteOlderThanAsync(Instant cutoff, CancellationToken ct = default) => repo.DeleteHistoryBeforeAsync(cutoff, ct);

    /// <summary>
    /// The actor exists nowhere but the audit log, so every settings change records it here. Writes go to the active
    /// event's row.
    /// </summary>
    /// <remarks>
    /// <c>LogAsync</c> takes no cancellation token, so nothing cancellable may sit between the commit and the audit
    /// call: the write runs on <see cref="CancellationToken.None"/>. A request aborted mid-<c>SaveChangesAsync</c>
    /// could otherwise commit the row while the await reports cancellation, landing the change without its actor.
    /// </remarks>
    private async Task ChangeSettingsAsync(
        Action<CityPlanningSettings, Instant> mutate,
        AuditActionDefinition action,
        string description,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var scope = await ResolveEventAsync(null, cancellationToken)
            ?? throw new InvalidOperationException("No active event: city planning has no event to write to.");
        var now = clock.GetCurrentInstant();

        var settingsId = await repo.MutateSettingsAsync(
            scope.Key, s => mutate(s, now), now, CancellationToken.None);

        await auditLog.LogAsync(
            action, nameof(CityPlanningSettings), settingsId, $"{scope.Event.EventName}: {description}", userId);
    }


    public async Task<CampPolygonSaveResult> SaveCampPolygonAsync(
        Guid campSeasonId, string geoJson, double areaSqm, Guid modifiedByUserId,
        string? note = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(geoJson) || !CityPlanningGeoJsonValidation.IsValidCampGeometry(geoJson))
            return new(string.Empty, 0, Refusal: "Invalid GeoJSON.");
        if (!double.IsFinite(areaSqm) || areaSqm < 0)
            return new(string.Empty, 0, Refusal: "Area must be finite and non-negative.");

        if (await campService.GetCampSeasonByIdAsync(campSeasonId, cancellationToken) is null)
            return new(string.Empty, 0, Refusal: "Camp season not found.");

        var now = clock.GetCurrentInstant();
        var polygon = await repo.SavePolygonAsync(
            campSeasonId, geoJson, areaSqm, modifiedByUserId, note ?? "Saved", now, cancellationToken);
        return new CampPolygonSaveResult(polygon.GeoJson, polygon.AreaSqm);
    }

    /// <summary>Null when the history entry is not one of this camp season's.</summary>
    public async Task<CampPolygonSaveResult?> RestoreCampPolygonVersionAsync(
        Guid campSeasonId, Guid historyId, Guid restoredByUserId,
        CancellationToken cancellationToken = default)
    {
        var entry = await repo.GetHistoryEntryAsync(campSeasonId, historyId, cancellationToken);
        if (entry is null) return null;

        var note = $"Restored from {entry.ModifiedAt.ToDateTimeUtc().ToInvariantTimestamp()} UTC";
        return await SaveCampPolygonAsync(
            campSeasonId, entry.GeoJson, entry.AreaSqm, restoredByUserId, note, cancellationToken);
    }

    public Task<int> CampSeasonsDeletingAsync(
        IReadOnlyCollection<Guid> campSeasonIds, CancellationToken cancellationToken = default) =>
        repo.DeletePolygonsForCampSeasonsAsync(campSeasonIds, cancellationToken);


    public Task OpenPlacementAsync(Guid userId, CancellationToken cancellationToken = default) =>
        ChangeSettingsAsync(
            (s, now) =>
            {
                s.PlacementOverride = true;
                s.OpenedAt = now;
            },
            CityPlanningAuditActions.CityPlanningPlacementOpened,
            "Forced barrio placement open (manual override of the schedule)",
            userId,
            cancellationToken);

    public Task ClosePlacementAsync(Guid userId, CancellationToken cancellationToken = default) =>
        ChangeSettingsAsync(
            (s, now) =>
            {
                s.PlacementOverride = false;
                s.ClosedAt = now;
            },
            CityPlanningAuditActions.CityPlanningPlacementClosed,
            "Forced barrio placement closed (manual override of the schedule)",
            userId,
            cancellationToken);

    public Task ClearPlacementOverrideAsync(Guid userId, CancellationToken cancellationToken = default) =>
        ChangeSettingsAsync(
            (s, _) => s.PlacementOverride = null,
            CityPlanningAuditActions.CityPlanningPlacementOverrideCleared,
            "Cleared the barrio placement override — placement follows the schedule",
            userId,
            cancellationToken);

    public Task OpenContainerPlacementAsync(Guid userId, CancellationToken cancellationToken = default) =>
        ChangeSettingsAsync(
            (s, now) =>
            {
                s.IsContainerPlacementOpen = true;
                s.ContainerPlacementOpenedAt = now;
            },
            CityPlanningAuditActions.CityPlanningContainerPlacementOpened,
            "Opened container placement",
            userId,
            cancellationToken);

    public Task CloseContainerPlacementAsync(Guid userId, CancellationToken cancellationToken = default) =>
        ChangeSettingsAsync(
            (s, now) =>
            {
                s.IsContainerPlacementOpen = false;
                s.ContainerPlacementClosedAt = now;
            },
            CityPlanningAuditActions.CityPlanningContainerPlacementClosed,
            "Closed container placement",
            userId,
            cancellationToken);

    public Task UpdateLimitZoneAsync(
        string geoJson, Guid userId, CancellationToken cancellationToken = default) =>
        ChangeSettingsAsync(
            (s, _) => s.LimitZoneGeoJson = geoJson,
            CityPlanningAuditActions.CityPlanningLimitZoneUpdated,
            "Uploaded the site boundary",
            userId,
            cancellationToken);

    public Task<GeoJsonUploadResult> UpdateLimitZoneFromUploadAsync(
        IFormFile? file, Guid userId, CancellationToken cancellationToken = default) =>
        UploadGeoJsonAsync(file, userId, UpdateLimitZoneAsync, cancellationToken);

    private static async Task<GeoJsonUploadResult> UploadGeoJsonAsync(
        IFormFile? file, Guid userId,
        Func<string, Guid, CancellationToken, Task> updateAsync,
        CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0)
            return new(false, "MissingFile");

        if (file.Length > MaxGeoJsonUploadBytes)
            return new(false, "FileTooLarge");

        string geoJson;
        using (var reader = new StreamReader(file.OpenReadStream()))
        {
            geoJson = await reader.ReadToEndAsync(cancellationToken);
            if (!CityPlanningGeoJsonValidation.IsValidOverlayGeoJson(geoJson))
                return new(false, "InvalidGeoJson");
        }

        await updateAsync(geoJson, userId, cancellationToken);
        return new(true);
    }

    public Task DeleteLimitZoneAsync(Guid userId, CancellationToken cancellationToken = default) =>
        ChangeSettingsAsync(
            (s, _) => s.LimitZoneGeoJson = null,
            CityPlanningAuditActions.CityPlanningLimitZoneDeleted,
            "Deleted the site boundary",
            userId,
            cancellationToken);

    public Task UpdateOfficialZonesAsync(
        string geoJson, Guid userId, CancellationToken cancellationToken = default) =>
        ChangeSettingsAsync(
            (s, _) => s.OfficialZonesGeoJson = geoJson,
            CityPlanningAuditActions.CityPlanningOfficialZonesUpdated,
            "Uploaded the official zones",
            userId,
            cancellationToken);

    public Task<GeoJsonUploadResult> UpdateOfficialZonesFromUploadAsync(
        IFormFile? file, Guid userId, CancellationToken cancellationToken = default) =>
        UploadGeoJsonAsync(file, userId, UpdateOfficialZonesAsync, cancellationToken);

    public Task DeleteOfficialZonesAsync(Guid userId, CancellationToken cancellationToken = default) =>
        ChangeSettingsAsync(
            (s, _) => s.OfficialZonesGeoJson = null,
            CityPlanningAuditActions.CityPlanningOfficialZonesDeleted,
            "Deleted the official zones",
            userId,
            cancellationToken);

    /// <summary>Furthest a schedule day may sit from gate opening, either side.</summary>
    internal const int MaxPlacementOffsetDays = 366;

    /// <summary>
    /// Null clears that marker. The days must run open ≤ close ≤ changeable-until, and a changeable-until day needs a
    /// closing day.
    /// </summary>
    public async Task<PlacementScheduleUpdateResult> UpdatePlacementScheduleAsync(
        int? opensOffset, int? closesOffset, int? changeableUntilOffset,
        Guid userId, CancellationToken cancellationToken = default)
    {
        if (new[] { opensOffset, closesOffset, changeableUntilOffset }
            .Any(o => o is { } days && (days < -MaxPlacementOffsetDays || days > MaxPlacementOffsetDays)))
            return new PlacementScheduleUpdateResult(false, "OutOfRange");
        if (opensOffset is { } opens && closesOffset is { } closes && closes < opens)
            return new PlacementScheduleUpdateResult(false, "ClosesBeforeOpens");
        if (changeableUntilOffset is { } until)
        {
            if (closesOffset is not { } closesDay)
                return new PlacementScheduleUpdateResult(false, "ChangeableWithoutClose");
            if (until < closesDay)
                return new PlacementScheduleUpdateResult(false, "ChangeableBeforeCloses");
        }

        await ChangeSettingsAsync(
            (s, _) =>
            {
                s.PlacementOpensOffset = opensOffset;
                s.PlacementClosesOffset = closesOffset;
                s.PlacementChangeableUntilOffset = changeableUntilOffset;
            },
            CityPlanningAuditActions.CityPlanningPlacementDatesUpdated,
            $"Set the barrio placement schedule (days from gate opening): opens {FormatOffset(opensOffset)}, " +
            $"closes {FormatOffset(closesOffset)}, changeable until {FormatOffset(changeableUntilOffset)}",
            userId,
            cancellationToken);
        return new PlacementScheduleUpdateResult(true);
    }

    private static string FormatOffset(int? offset) => offset is { } days ? days.ToString("+0;-0;0", CultureInfo.InvariantCulture) : "unset";


    public async Task<List<CampPolygonDto>> GetCampPolygonsAsync(
        Guid eventSettingsId, CancellationToken cancellationToken = default)
    {
        var displayData = await BuildSeasonDisplayDataAsync(eventSettingsId, cancellationToken);
        var seasonIds = displayData.Keys.ToList();

        var polygons = await repo.GetPolygonsByCampSeasonIdsAsync(seasonIds, cancellationToken);

        return polygons
            .Select(p =>
            {
                var data = displayData[p.CampSeasonId];
                return new CampPolygonDto(
                    p.CampSeasonId,
                    data.CampId,
                    data.Name,
                    data.CampSlug,
                    p.GeoJson,
                    p.AreaSqm,
                    data.SoundZone,
                    SpaceSizeToSqm(data.SpaceRequirement));
            })
            .ToList();
    }

    public async Task<List<CampSeasonSummaryDto>> GetCampSeasonsWithoutCampPolygonAsync(
        Guid eventSettingsId, CancellationToken cancellationToken = default)
    {
        var displayData = await BuildSeasonDisplayDataAsync(eventSettingsId, cancellationToken);
        var seasonIds = displayData.Keys.ToList();

        var polygonSeasonIds = await repo.GetCampSeasonIdsWithPolygonAsync(seasonIds, cancellationToken);
        var polygonSeasonIdSet = new HashSet<Guid>(polygonSeasonIds);

        return displayData
            .Where(kvp => !polygonSeasonIdSet.Contains(kvp.Key))
            .Select(kvp => new CampSeasonSummaryDto(
                kvp.Key, kvp.Value.Name, kvp.Value.CampSlug,
                SpaceSizeToSqm(kvp.Value.SpaceRequirement), kvp.Value.SoundZone))
            .ToList();
    }

    private async Task<Dictionary<Guid, (string Name, string CampSlug, SoundZone? SoundZone, SpaceSize? SpaceRequirement, Guid CampId)>> BuildSeasonDisplayDataAsync(
        Guid eventSettingsId, CancellationToken cancellationToken)
    {
        var camps = await campService.GetCampsForEventAsync(eventSettingsId, cancellationToken);
        return camps
            .SelectMany(c => c.Seasons.Where(s => s.EventSettingsId == eventSettingsId), (c, s) =>
                (SeasonId: s.Id, Data: (s.Name, c.Slug, s.SoundZone, s.SpaceRequirement, c.Id)))
            .ToDictionary(x => x.SeasonId, x => x.Data);
    }

    // Adding a SpaceSize value needs a matching case here.
    private static double? SpaceSizeToSqm(SpaceSize? size) =>
        size switch
        {
            SpaceSize.Sqm150 => 150,
            SpaceSize.Sqm300 => 300,
            SpaceSize.Sqm450 => 450,
            SpaceSize.Sqm600 => 600,
            SpaceSize.Sqm800 => 800,
            SpaceSize.Sqm1000 => 1000,
            SpaceSize.Sqm1200 => 1200,
            SpaceSize.Sqm1500 => 1500,
            SpaceSize.Sqm1800 => 1800,
            SpaceSize.Sqm2200 => 2200,
            SpaceSize.Sqm2800 => 2800,
            _ => null
        };

    /// <summary>The schedule counts from <paramref name="evt"/>'s gate opening.</summary>
    private CityPlanningSettingsDto ToDto(CityPlanningSettings settings, EventSettingsInfo evt)
    {
        var gateOpening = evt.GateOpeningDate;
        var opensOn = DayFromGate(gateOpening, settings.PlacementOpensOffset);
        var closesOn = DayFromGate(gateOpening, settings.PlacementClosesOffset);
        var changeableUntilOn = DayFromGate(gateOpening, settings.PlacementChangeableUntilOffset);

        return new CityPlanningSettingsDto(
            evt.Id,
            evt.EventName,
            GetPlacementState(settings.PlacementOverride, opensOn, closesOn, changeableUntilOn, evt),
            settings.PlacementOverride,
            settings.OpenedAt,
            settings.ClosedAt,
            settings.PlacementOpensOffset,
            settings.PlacementClosesOffset,
            settings.PlacementChangeableUntilOffset,
            opensOn,
            closesOn,
            changeableUntilOn,
            settings.LimitZoneGeoJson,
            settings.OfficialZonesGeoJson,
            settings.IsContainerPlacementOpen);
    }

    private static LocalDate? DayFromGate(LocalDate gateOpening, int? offset) => offset is { } days ? gateOpening.PlusDays(days) : null;

    /// <summary>
    /// A manual override wins. Otherwise, by today's date in the event's time zone: open from the opening day through
    /// the closing day (inclusive), then adjust-only through the changeable-until day, then closed. No opening day
    /// means closed.
    /// </summary>
    private BarrioPlacementState GetPlacementState(
        bool? placementOverride,
        LocalDate? opensOn,
        LocalDate? closesOn,
        LocalDate? changeableUntilOn,
        EventSettingsInfo evt)
    {
        if (placementOverride is { } forced)
            return forced ? BarrioPlacementState.Open : BarrioPlacementState.Closed;

        if (opensOn is not { } opens)
            return BarrioPlacementState.Closed;

        var today = clock.TodayIn(evt.TimeZone);

        if (today < opens)
            return BarrioPlacementState.Closed;
        if (closesOn is not { } closes || today <= closes)
            return BarrioPlacementState.Open;
        if (changeableUntilOn is { } until && today <= until)
            return BarrioPlacementState.Changeable;
        return BarrioPlacementState.Closed;
    }

    public async Task<List<CampPolygonHistoryEntryDto>> GetCampPolygonHistoryAsync(
        Guid campSeasonId, CancellationToken cancellationToken = default)
    {
        var rows = await repo.GetHistoryForCampSeasonAsync(campSeasonId, cancellationToken);
        if (rows.Count == 0)
        {
            return [];
        }

        var userIds = rows.Select(r => r.ModifiedByUserId);
        var users = await userService.GetUserInfosAsync(userIds, cancellationToken);

        return rows.Select(h =>
        {
            var displayName = users.TryGetValue(h.ModifiedByUserId, out var user) && !string.IsNullOrEmpty(user.BurnerName)
                ? user.BurnerName
                : h.ModifiedByUserId.ToString();

            return new CampPolygonHistoryEntryDto(
                h.Id,
                displayName,
                h.ModifiedAt,
                h.AreaSqm,
                h.Note,
                h.GeoJson);
        }).ToList();
    }

    public async Task<bool> IsCityPlanningTeamMemberAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        // Both sides lower-cased, so case never decides. No configured slug means no exemption, not a blanket one.
        var configuredSlug = options.Value.CityPlanningTeamSlug;
        if (string.IsNullOrWhiteSpace(configuredSlug)) return false;

        var normalizedSlug = configuredSlug.ToLowerInvariant();
        var team = (await teamService.GetTeamsAsync(cancellationToken)).Values
            .FirstOrDefault(t =>
                string.Equals(t.Slug.ToLowerInvariant(), normalizedSlug, StringComparison.Ordinal) ||
                string.Equals(t.CustomSlug?.ToLowerInvariant(), normalizedSlug, StringComparison.Ordinal));
        return team is { IsActive: true } && team.Members.Any(m => m.UserId == userId);
    }

    /// <summary>The camps whose season for the event <paramref name="userId"/> leads.</summary>
    public async Task<IReadOnlyList<CampInfo>> GetLeadCampsAsync(
        Guid userId, Guid eventSettingsId, CancellationToken cancellationToken = default)
    {
        var camps = await campService.GetCampsForEventAsync(eventSettingsId, cancellationToken);
        return camps.Where(camp => LeadSeasonOf(camp, userId, eventSettingsId) is not null).ToList();
    }

    internal static CampSeasonInfo? LeadSeasonOf(CampInfo camp, Guid userId, Guid eventSettingsId) =>
        camp.Seasons.FirstOrDefault(s => s.EventSettingsId == eventSettingsId && s.IsLead(userId));

    public async Task<bool> CanUserEditAsync(
        Guid userId, Guid campSeasonId, CancellationToken cancellationToken = default)
    {
        // Team-specific access only; Admin and CampsAdmin pass at the controller through the map-admin policy.
        if (await IsCityPlanningTeamMemberAsync(userId, cancellationToken)) return true;

        var settings = await GetSettingsAsync(cancellationToken: cancellationToken);
        if (settings is null || settings.PlacementState == BarrioPlacementState.Closed) return false;

        var season = await campService.GetCampSeasonByIdAsync(campSeasonId, cancellationToken);
        if (season is null) return false;
        if (season.EventSettingsId != settings.EventSettingsId) return false;

        if (!season.IsLead(userId)) return false;

        // After the open window a lead may still adjust the polygon they placed, never create one.
        return settings.PlacementState == BarrioPlacementState.Open
            || (await repo.GetCampSeasonIdsWithPolygonAsync([campSeasonId], cancellationToken)).Count > 0;
    }

    /// <summary>
    /// The settings of <paramref name="eventSettingsId"/>, or of the active event when null. Null when that event
    /// does not exist. Never writes: an unconfigured event reads as unpersisted defaults.
    /// </summary>
    public async Task<CityPlanningSettingsDto?> GetSettingsAsync(
        Guid? eventSettingsId = null, CancellationToken cancellationToken = default)
    {
        if (await ResolveEventAsync(eventSettingsId, cancellationToken) is not { } scope)
            return null;

        var settings = await repo.GetSettingsAsync(scope.Key, cancellationToken)
            ?? new CityPlanningSettings { Id = Guid.Empty, Year = scope.Event.Year };
        return ToDto(settings, scope.Event);
    }

    public async Task<bool> IsContainerPlacementOpenAsync(
        Guid eventSettingsId, CancellationToken cancellationToken = default) =>
        await ResolveEventAsync(eventSettingsId, cancellationToken) is { } scope
        && (await repo.GetSettingsAsync(scope.Key, cancellationToken))?.IsContainerPlacementOpen == true;

    public async Task<string?> GetLegacyRegistrationInfoAsync(
        Guid eventSettingsId, CancellationToken cancellationToken = default) =>
        await ResolveEventAsync(eventSettingsId, cancellationToken) is { } scope
            ? (await repo.GetSettingsAsync(scope.Key, cancellationToken))?.RegistrationInfo
            : null;

    /// <summary>
    /// <paramref name="eventSettingsId"/>, or the active event when null, with the key to its settings row. Null when
    /// there is no such event.
    /// </summary>
    private async Task<EventScope?> ResolveEventAsync(Guid? eventSettingsId, CancellationToken ct)
    {
        var evt = eventSettingsId is { } id
            ? await settingsService.GetEventSettingsByIdAsync(id, ct)
            : settingsService.GetActiveEventSettings();
        if (evt is null) return null;

        var owner = PickEventForYear(await settingsService.GetAllEventSettingsAsync(ct), evt.Year);
        return new EventScope(evt, new CityPlanningEventKey(evt.Id, evt.Year, owner?.Id == evt.Id));
    }

    /// <summary>
    /// The event an unstamped row of <paramref name="year"/> belongs to: the earliest of that year by gate opening,
    /// deleted ones aside. Null when the year has no event; such rows stay unstamped.
    /// </summary>
    internal static EventSettingsInfo? PickEventForYear(IReadOnlyList<EventSettingsInfo> events, int year) =>
        events
            .Where(e => e.Year == year && e.Status != EventSettingsStatus.Deleted)
            .OrderBy(e => e.GateOpeningDate)
            .FirstOrDefault();

    /// <summary>Unstamped settings rows and the event each will get; rows of a year with no event are left out.</summary>
    public async Task<IReadOnlyList<(Guid Id, int Year, EventSettingsInfo Event)>> GetEventIdPlanAsync(
        CancellationToken ct = default)
    {
        var events = await settingsService.GetAllEventSettingsAsync(ct);
        return
        [
            .. (await repo.GetUnstampedSettingsAsync(ct))
            .Select(r => (r.Id, r.Year, Event: PickEventForYear(events, r.Year)))
            .Where(r => r.Event is not null)
            .Select(r => (r.Id, r.Year, r.Event!))
        ];
    }

    public async Task<int> StampEventIdsAsync(CancellationToken ct = default)
    {
        var eventByYear = (await GetEventIdPlanAsync(ct))
            .Select(p => (p.Year, p.Event.Id))
            .Distinct()
            .ToDictionary(p => p.Year, p => p.Id);
        return await repo.StampEventIdsAsync(eventByYear, ct);
    }

    private sealed record EventScope(EventSettingsInfo Event, CityPlanningEventKey Key);

    /// <summary>Null when a non-admin viewer leads no camp in the event. Exports are never phase-gated.</summary>
    public async Task<string?> ExportContainersAsGeoJsonAsync(
        Guid eventSettingsId, Guid userId, bool isMapAdmin, CancellationToken cancellationToken = default)
    {
        var userCampIds = (await GetLeadCampsAsync(userId, eventSettingsId, cancellationToken))
            .Select(camp => camp.Id).ToHashSet();

        if (!isMapAdmin && userCampIds.Count == 0)
        {
            return null;
        }

        var allContainers = await containerService.GetAllAsync(cancellationToken);
        var placements = await containerService.GetPlacementsForEventAsync(eventSettingsId, cancellationToken);
        var containersById = allContainers.ToDictionary(c => c.Id, c => c);

        var placed = placements
            .Where(p => p.LocationGeoJson is not null)
            .Where(p => containersById.ContainsKey(p.ContainerId))
            .Select(p => (Placement: p, Container: containersById[p.ContainerId]))
            .Where(t => isMapAdmin || userCampIds.Contains(t.Container.CampId))
            .ToList();

        var features = placed.Select(t =>
        {
            var f = JsonSerializer.Deserialize<System.Text.Json.Nodes.JsonObject>(t.Placement.LocationGeoJson!);
            var props = f?["properties"]?.AsObject();
            if (props != null)
            {
                props["containerId"] = t.Container.Id.ToString();
                props["containerName"] = t.Container.Name;
                props["type"] = "Container";
            }
            return f;
        });

        var collection = new System.Text.Json.Nodes.JsonObject
        {
            ["type"] = "FeatureCollection",
            ["features"] = new System.Text.Json.Nodes.JsonArray(features.Select(f => (System.Text.Json.Nodes.JsonNode?)f).ToArray()),
        };

        return collection.ToJsonString();
    }

    /// <summary>Of <paramref name="eventSettingsId"/>, or the active event when null; null when there is no such event.</summary>
    public async Task<string?> ExportAsGeoJsonAsync(Guid? eventSettingsId, CancellationToken cancellationToken = default)
    {
        if (await ResolveEventAsync(eventSettingsId, cancellationToken) is not { Event: var evt })
            return null;
        var displayData = await BuildSeasonDisplayDataAsync(evt.Id, cancellationToken);
        var seasonIds = displayData.Keys.ToList();

        var polygons = await repo.GetPolygonsByCampSeasonIdsAsync(seasonIds, cancellationToken);

        var features = polygons.Select(p =>
        {
            var data = displayData[p.CampSeasonId];
            using var doc = JsonDocument.Parse(p.GeoJson);
            var geom = doc.RootElement.TryGetProperty("geometry", out var g) ? g : doc.RootElement;
            return new
            {
                type = "Feature",
                geometry = geom.Clone(),
                properties = new
                {
                    campName = data.Name,
                    campSlug = data.CampSlug,
                    year = evt.Year,
                    eventName = evt.EventName,
                    areaSqm = p.AreaSqm
                }
            };
        }).ToList();

        return JsonSerializer.Serialize(
            new { type = "FeatureCollection", features },
            new JsonSerializerOptions { WriteIndented = true });
    }
}
