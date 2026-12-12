using Humans.Settings.Contracts;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using Humans.EarlyEntry.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Users.Contracts;

namespace Humans.Camps.Services;

/// <summary>
/// Year- and event-keyed reads are filtered snapshots, not separate cache entries. Also carries <see cref="ICampRoleService"/>
/// and <see cref="IUserDataContributor"/>: role writes and GDPR erasure change rows the projection serves.
/// </summary>
internal sealed class CachingCampService(
    IServiceScopeFactory scopeFactory,
    IClock clock,
    ILogger<CachingCampService> logger) : TrackedCache<Guid, CampInfo>("Camp.CampInfo", warmOnStartup: true, logger),
    ICampManagement, ICampLeadDirectory, ICampSeeding, ICampRoleCampAccess, IUserMerge, ICampRoleService, IUserDataContributor,
    IEventSettingsChangeListener
{
    /// <summary>DI key for the undecorated inner <see cref="ICampManagement"/>.</summary>
    public const string InnerServiceKey = "camp-inner";

    private readonly SemaphoreSlim _settingsLock = new(1, 1);
    private CampSettingsInfo? _settings;
    private int _settingsVersion;
    // Years populated by warmup; cold-year reads fall back to the inner service.
    private volatile IReadOnlySet<int>? _warmYears;

    public async Task<CampInfo?> GetCampBySlugAsync(string slug, CancellationToken cancellationToken = default)
    {
        await EnsureWarmedAsync(cancellationToken);
        var normalizedSlug = slug.ToLowerInvariant();
        var cached = Values.FirstOrDefault(camp =>
            string.Equals(camp.Slug, normalizedSlug, StringComparison.Ordinal));
        return cached ?? await WithInnerAsync(inner => inner.GetCampBySlugAsync(slug, cancellationToken));
    }

    public async Task<CampInfo?> GetCampByIdAsync(Guid campId, CancellationToken cancellationToken = default)
    {
        // Cold camps (a year warmup never covered) fall back to the inner service.
        await EnsureWarmedAsync(cancellationToken);
        return TryGet(campId, out var cached)
            ? cached
            : await WithInnerAsync(inner => inner.GetCampByIdAsync(campId, cancellationToken));
    }

    public async Task<IReadOnlyList<CampInfo>> GetCampsForYearAsync(
        int year, CancellationToken cancellationToken = default)
    {
        await EnsureWarmedAsync(cancellationToken);
        // Cold year — fall back to inner service so admin/year-driven flows
        // that pass arbitrary years still get correct results.
        var warmYears = _warmYears;
        if (warmYears is null || !warmYears.Contains(year))
        {
            return await WithInnerAsync(inner => inner.GetCampsForYearAsync(year, cancellationToken));
        }

        var snapshot = Values;
        var result = new List<CampInfo>(snapshot.Count);
        foreach (var camp in snapshot)
        {
            if (camp.Seasons.Any(s => s.Year == year))
            {
                result.Add(camp with { Seasons = camp.Seasons.Where(s => s.Year == year).ToList() });
            }
        }
        return result;
    }

    public async Task<IReadOnlyList<CampInfo>> GetCampsForEventAsync(
        Guid eventSettingsId, CancellationToken cancellationToken = default)
    {
        var targetEvent = (await GetSettingsAsync(cancellationToken)).Events
            .FirstOrDefault(e => e.EventSettingsId == eventSettingsId);
        return targetEvent is null
            ? []
            : CampService.FilterToEvent(await GetCampsForYearAsync(targetEvent.Year, cancellationToken), eventSettingsId);
    }

    public async Task<CampSettingsInfo> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = _settings ?? await LoadSettingsAsync(cancellationToken);
        // The active event is Settings-owned and making another event active is not a change this section hears
        // about, so it is resolved live on every read; only the rest of the snapshot is cached.
        var (activeYear, activeEventId) = GetActiveEvent();
        return snapshot with { PublicYear = activeYear, ActiveEventSettingsId = activeEventId };
    }

    public Task<IReadOnlyList<EarlyEntryGrant>> GetEarlyEntriesAsync(CancellationToken ct) =>
        WithInnerAsync(inner => inner.GetEarlyEntriesAsync(ct));

    public (int Year, Guid? EventSettingsId) GetActiveEvent()
    {
        using var scope = scopeFactory.CreateScope();
        return scope.ServiceProvider.GetRequiredKeyedService<ICampManagement>(InnerServiceKey).GetActiveEvent();
    }

    // Sharing is viewer-specific. Never put filtered declarations in the shared camp snapshot.
    public Task<IReadOnlyDictionary<Guid, CampingInfo>> GetVisibleCampingAsync(
        Guid? eventSettingsId = null, CancellationToken ct = default) =>
        WithInnerAsync(inner => inner.GetVisibleCampingAsync(eventSettingsId, ct));

    public Task<MyCampingPlan?> GetMyPlanAsync(CancellationToken ct = default) =>
        WithInnerAsync(inner => inner.GetMyPlanAsync(ct));

    public Task<string?> DeclareCampingAsync(Guid eventSettingsId, CampingChoice choice,
        CampingVisibility visibility, Guid? campId, CancellationToken ct = default) =>
        MutateAsync(async () =>
        {
            var error = await WithInnerAsync(inner =>
                inner.DeclareCampingAsync(eventSettingsId, choice, visibility, campId, ct));
            // Switching camps can withdraw a pending request in a different camp.
            if (error is null) RefreshAll();
            return error;
        });

    public Task<IReadOnlyList<FreeCampingResources>> GetFreeCampingAsync(CancellationToken ct = default) =>
        WithInnerAsync(inner => inner.GetFreeCampingAsync(ct));

    public Task<bool> SaveFreeCampingAsync(Guid eventSettingsId, string? freeWaterUrl, string? freeCampingMapUrl,
        string? freeCampingGuide, CancellationToken ct = default) =>
        WithInnerAsync(inner => inner.SaveFreeCampingAsync(
            eventSettingsId, freeWaterUrl, freeCampingMapUrl, freeCampingGuide, ct));

    public async Task<CampUserInfo> GetCampUserInfoAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        // The active event's year is always warm (warmup seeds it), so both calls below
        // are served from the dict — no DB round-trip for the human card / Shifts view.
        var settings = await GetSettingsAsync(cancellationToken);
        if (settings.ActiveEvent is not { } activeEvent)
        {
            return CampUserInfo.None;
        }

        var camps = await GetCampsForYearAsync(activeEvent.Year, cancellationToken);
        return CampUserInfo.Resolve(camps, activeEvent.EventSettingsId, userId);
    }

    public Task<CampEditData?> GetCampEditDataAsync(
        Guid campId, Guid? eventSettingsId = null, CancellationToken cancellationToken = default) =>
        WithInnerAsync(inner => inner.GetCampEditDataAsync(campId, eventSettingsId, cancellationToken));

    // A camp surfaces in global search only when its active-event season is publicly visible.
    private static readonly CampSeasonStatus[] PublicCampSeasonStatuses =
        [CampSeasonStatus.Active, CampSeasonStatus.Full];

    public async Task<IReadOnlyList<CampSearchHit>> SearchAsync(
        string query, int max, CancellationToken cancellationToken = default)
    {
        // Served from the cached CampInfo snapshot — search must never hit the DB. The active event's
        // year is always warm, so both the settings read and GetCampsForEventAsync stay in-cache.
        if (string.IsNullOrWhiteSpace(query) || max <= 0)
            return [];

        var activeEventId = (await GetSettingsAsync(cancellationToken)).ActiveEventSettingsId;

        // A pasted GUID jumps straight to that camp (any status).
        if (Guid.TryParse(query, out var id))
        {
            await EnsureWarmedAsync(cancellationToken);
            var camp = Values.FirstOrDefault(c => c.Id == id);
            if (camp is null)
                return [];
            var byIdSeason = activeEventId is { } eventId ? camp.GetSeasonForEvent(eventId) : null;
            return
            [
                new CampSearchHit(
                    camp.Id, byIdSeason?.Name ?? camp.Slug, StringSearchExtensions.ExactNameScore)
            ];
        }

        // Case-insensitive name match against the active-event season name, public statuses only.
        if (activeEventId is null)
            return [];
        var camps = await GetCampsForEventAsync(activeEventId.Value, cancellationToken);
        var trimmed = query.Trim();
        var hits = new List<CampSearchHit>();
        foreach (var camp in camps)
        {
            var season = camp.Seasons.FirstOrDefault(s =>
                PublicCampSeasonStatuses.Contains(s.Status)
                && s.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase));
            if (season is not null)
                hits.Add(new CampSearchHit(camp.Id, season.Name, season.Name.NameMatchScore(trimmed)));
        }

        return hits
            .OrderByDescending(hit => hit.Score)
            .ThenBy(hit => hit.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(hit => hit.CampId)
            .Take(max)
            .ToList();
    }

    public async Task<CampSeasonInfo?> GetCampSeasonByIdAsync(
        Guid campSeasonId, CancellationToken cancellationToken = default)
    {
        await EnsureWarmedAsync(cancellationToken);
        foreach (var camp in Values)
        {
            var season = camp.Seasons.FirstOrDefault(s => s.Id == campSeasonId);
            if (season is not null) return season;
        }

        return await WithInnerAsync(inner => inner.GetCampSeasonByIdAsync(campSeasonId, cancellationToken));
    }

    public Task<CampMemberLookup?> GetCampMemberStatusAsync(Guid campMemberId, CancellationToken cancellationToken = default) =>
        WithInnerAsync(inner => inner.GetCampMemberStatusAsync(campMemberId, cancellationToken));

    public async Task<IReadOnlyList<(Guid CampId, string CampName, string CampSlug, Guid CampSeasonId,
            CampSeasonStatus Status, int TargetMemberCount, int? JoinedMemberCount)>>
        GetCampSeasonsForComplianceAsync(Guid eventSettingsId, CancellationToken ct = default)
    {
        var camps = await GetCampsForEventAsync(eventSettingsId, ct);
        return camps
            .SelectMany(camp => camp.Seasons
                .Select(season => (
                    CampId: camp.Id,
                    CampName: season.Name,
                    CampSlug: camp.Slug,
                    CampSeasonId: season.Id,
                    season.Status,
                    TargetMemberCount: season.MemberCount,
                    season.JoinedMemberCount)))
            .ToList();
    }

    public Task<CampWriteResult<Camp>> CreateCampAsync(
        string name, string contactEmail, string contactPhone,
        string? webOrSocialUrl, List<CampLink>? links, bool isSwissCamp, int timesAtNowhere,
        CampSeasonData seasonData, List<string>? historicalNames, Guid eventSettingsId,
        CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            var camp = await WithInnerAsync(inner => inner.CreateCampAsync(
                name, contactEmail, contactPhone, webOrSocialUrl,
                links, isSwissCamp, timesAtNowhere, seasonData, historicalNames, eventSettingsId,
                cancellationToken));
            if (camp.Value is { } created) InvalidateCamp(created.Id);
            return camp;
        });

    public Task<CampWriteResult<CampSeason>> OptInToSeasonAsync(
        Guid campId, Guid eventSettingsId, CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            var result = await WithInnerAsync(inner => inner.OptInToSeasonAsync(campId, eventSettingsId, cancellationToken));
            InvalidateCamp(campId);
            return result;
        });

    public Task<CampUpdateResult> UpdateSeasonAsync(
        Guid scopedCampId, Guid seasonId, CampSeasonData data, CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            var result = await WithInnerAsync(inner => inner.UpdateSeasonAsync(scopedCampId, seasonId, data, cancellationToken));
            await InvalidateBySeasonAsync(seasonId, cancellationToken);
            return result;
        });

    public Task<CampAdminMutationResult> ApproveSeasonAsync(
        Guid seasonId, string? notes, CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            var result = await WithInnerAsync(inner => inner.ApproveSeasonAsync(seasonId, notes, cancellationToken));
            if (result.Succeeded) await InvalidateBySeasonAsync(seasonId, cancellationToken);
            return result;
        });

    public Task<CampAdminMutationResult> RejectSeasonAsync(
        Guid seasonId, string notes, CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            var result = await WithInnerAsync(inner => inner.RejectSeasonAsync(seasonId, notes, cancellationToken));
            if (result.Succeeded) await InvalidateBySeasonAsync(seasonId, cancellationToken);
            return result;
        });

    public Task<CampUpdateResult> WithdrawSeasonAsync(
        Guid scopedCampId, Guid seasonId, CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            var result = await WithInnerAsync(inner => inner.WithdrawSeasonAsync(scopedCampId, seasonId, cancellationToken));
            await InvalidateBySeasonAsync(seasonId, cancellationToken);
            return result;
        });

    public Task<CampAdminMutationResult> ReactivateSeasonAsync(Guid seasonId, CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            var result = await WithInnerAsync(inner => inner.ReactivateSeasonAsync(seasonId, cancellationToken));
            if (result.Succeeded) await InvalidateBySeasonAsync(seasonId, cancellationToken);
            return result;
        });

    public Task<CampUpdateResult> MarkSeasonFullAsync(
        Guid scopedCampId, Guid seasonId, CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            var result = await WithInnerAsync(inner => inner.MarkSeasonFullAsync(scopedCampId, seasonId, cancellationToken));
            await InvalidateBySeasonAsync(seasonId, cancellationToken);
            return result;
        });

    public Task<CampUpdateResult> UpdateCampAsync(
        CampUpdateInput input, CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            var result = await WithInnerAsync(inner => inner.UpdateCampAsync(input, cancellationToken));
            // The inner can report failure after committing camp fields.
            InvalidateCamp(input.CampId);
            return result;
        });

    public Task<CampAdminMutationResult> DeleteCampAsync(Guid campId, CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            var result = await WithInnerAsync(inner => inner.DeleteCampAsync(campId, cancellationToken));
            // Tombstone without flipping warmth — preserves the all-rows invariant.
            DeleteKey(campId);
            return result;
        });

    public Task<CampUpdateResult> AddHistoricalNameAsync(
        Guid campId, string name, CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            var result = await WithInnerAsync(inner => inner.AddHistoricalNameAsync(campId, name, cancellationToken));
            InvalidateCamp(campId);
            return result;
        });

    public Task<CampUpdateResult> RemoveHistoricalNameAsync(
        Guid scopedCampId, Guid historicalNameId, CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            var result = await WithInnerAsync(inner => inner.RemoveHistoricalNameAsync(scopedCampId, historicalNameId, cancellationToken));
            InvalidateCamp(scopedCampId);
            return result;
        });

    public Task<CampUpdateResult> UploadImageAsync(
        Guid campId, Stream fileStream, string fileName, string contentType, long length,
        CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            var result = await WithInnerAsync(inner => inner.UploadImageAsync(
                campId, fileStream, fileName, contentType, length, cancellationToken));
            if (result.Succeeded)
                InvalidateCamp(campId);
            return result;
        });

    public Task<CampUpdateResult> DeleteImageAsync(
        Guid scopedCampId, Guid imageId, CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            var result = await WithInnerAsync(inner => inner.DeleteImageAsync(scopedCampId, imageId, cancellationToken));
            InvalidateCamp(scopedCampId);
            return result;
        });

    public Task ReorderImagesAsync(
        Guid campId, List<Guid> imageIdsInOrder, CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            await WithInnerAsync(inner => inner.ReorderImagesAsync(campId, imageIdsInOrder, cancellationToken));
            InvalidateCamp(campId);
        });

    public Task<IReadOnlyList<CampEventRegistration>> GetRegistrationByEventAsync(CancellationToken cancellationToken = default) =>
        WithInnerAsync(inner => inner.GetRegistrationByEventAsync(cancellationToken));

    public Task OpenSeasonAsync(Guid eventSettingsId, CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            await WithInnerAsync(inner => inner.OpenSeasonAsync(eventSettingsId, cancellationToken));
            // Registration changes alter which years the decorator warms.
            RefreshAll();
            await InvalidateSettingsAsync(cancellationToken);
        });

    public Task SetRegistrationInfoAsync(
        Guid eventSettingsId, string? registrationInfo, CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            await WithInnerAsync(inner => inner.SetRegistrationInfoAsync(eventSettingsId, registrationInfo, cancellationToken));
            await InvalidateSettingsAsync(cancellationToken);
        });

    public Task CloseSeasonAsync(Guid eventSettingsId, CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            await WithInnerAsync(inner => inner.CloseSeasonAsync(eventSettingsId, cancellationToken));
            RefreshAll();
            await InvalidateSettingsAsync(cancellationToken);
        });

    /// <summary>
    /// The registration catalogue and active event are derived from Settings, so an event save can change them. Bumps the version so a load already in flight returns its result without publishing it.
    /// </summary>
    public void EventSettingsChanged(Guid eventSettingsId)
    {
        Interlocked.Increment(ref _settingsVersion);
        _settings = null;
        RefreshAll();
    }

    public Task SetNameLockDateAsync(
        Guid eventSettingsId, LocalDate lockDate, CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            await WithInnerAsync(inner => inner.SetNameLockDateAsync(eventSettingsId, lockDate, cancellationToken));
            // Touches every season of the event — RefreshAll.
            RefreshAll();
            await InvalidateSettingsAsync(cancellationToken);
        });

    // Membership writes — invalidate the parent camp (EeGrantedCount + MemberCount move).

    public Task<CampMemberRequestResult> RequestCampMembershipAsync(
        Guid campId, CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            var result = await WithInnerAsync(inner => inner.RequestCampMembershipAsync(campId, cancellationToken));
            InvalidateCamp(campId);
            return result;
        });

    public Task<CampMembershipMutationResult> ApproveCampMemberAsync(
        Guid scopedCampId, Guid campMemberId,
        CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            var result = await WithInnerAsync(inner => inner.ApproveCampMemberAsync(scopedCampId, campMemberId, cancellationToken));
            InvalidateCamp(scopedCampId);
            return result;
        });

    public Task<CampMembershipMutationResult> RejectCampMemberAsync(
        Guid scopedCampId, Guid campMemberId,
        CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            var result = await WithInnerAsync(inner => inner.RejectCampMemberAsync(scopedCampId, campMemberId, cancellationToken));
            InvalidateCamp(scopedCampId);
            return result;
        });

    public Task<CampMembershipMutationResult> RemoveCampMemberAsync(
        Guid scopedCampId, Guid campMemberId,
        CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            var result = await WithInnerAsync(inner => inner.RemoveCampMemberAsync(scopedCampId, campMemberId, cancellationToken));
            InvalidateCamp(scopedCampId);
            return result;
        });

    public Task<AddCampMemberOutcome> AddCampMemberToActiveSeasonAsync(
        Guid campId, Guid userId,
        CancellationToken cancellationToken = default, Guid? eventSettingsId = null) =>
        MutateAsync(async () =>
        {
            var result = await WithInnerAsync(inner => inner.AddCampMemberToActiveSeasonAsync(
                campId, userId, cancellationToken, eventSettingsId));
            InvalidateCamp(campId);
            return result;
        });

    public Task<AssignCampRoleOutcome> AddMemberWithRoleAsync(
        Guid campId, Guid roleDefinitionId, Guid userId,
        CancellationToken cancellationToken = default, Guid? eventSettingsId = null) =>
        MutateAsync(async () =>
        {
            var result = await WithInnerAsync(inner => inner.AddMemberWithRoleAsync(
                campId, roleDefinitionId, userId, cancellationToken, eventSettingsId));
            // The assignment lands in every camp's role projection, not only this camp's.
            if (result == AssignCampRoleOutcome.Assigned) RefreshAll(); else InvalidateCamp(campId);
            return result;
        });

    public Task<CampMembershipMutationResult> WithdrawCampMembershipRequestAsync(
        Guid campMemberId, CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            // No campId on the API surface — RefreshAll.
            var result = await WithInnerAsync(inner => inner.WithdrawCampMembershipRequestAsync(campMemberId, cancellationToken));
            RefreshAll();
            return result;
        });

    public Task<CampMembershipMutationResult> LeaveCampAsync(
        Guid campMemberId, CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            // No campId on the API surface; can move EeGrantedCount — RefreshAll on success.
            var result = await WithInnerAsync(inner => inner.LeaveCampAsync(campMemberId, cancellationToken));
            if (result.Succeeded)
                RefreshAll();
            return result;
        });

    public Task<CampAdminMutationResult> SetCampSeasonEeSlotCountAsync(
        Guid campSeasonId, int slotCount,
        CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            var result = await WithInnerAsync(inner => inner.SetCampSeasonEeSlotCountAsync(campSeasonId, slotCount, cancellationToken));
            if (result.Succeeded)
                await InvalidateBySeasonAsync(campSeasonId, cancellationToken);
            return result;
        });

    public Task<SetEarlyEntryOutcome> SetEarlyEntryAsync(
        Guid scopedCampId, Guid campMemberId, bool granted,
        CancellationToken cancellationToken = default) =>
        MutateAsync(async () =>
        {
            var result = await WithInnerAsync(inner => inner.SetEarlyEntryAsync(
                scopedCampId, campMemberId, granted, cancellationToken));
            InvalidateCamp(scopedCampId);
            return result;
        });

    public Task ReassignAsync(
        Guid mergedFromUserId, Guid mergedToUserId, Guid actorUserId, Instant now,
        CancellationToken ct) =>
        MutateAsync(async () =>
        {
            await WithInnerMergeAsync(inner => inner.ReassignAsync(mergedFromUserId, mergedToUserId, actorUserId, now, ct));
            // Lead reassignment can touch any camp — RefreshAll.
            RefreshAll();
        });

    // ICampRoleService — role-definition edits and assignment changes reshape the cached
    // role projection, so each write that changed something drops it. Reads pass through.

    Task<IReadOnlyList<CampRoleDefinitionInfo>> ICampRoleService.ListDefinitionsAsync(
        bool includeDeactivated, CancellationToken ct) =>
        WithInnerRolesAsync(inner => inner.ListDefinitionsAsync(includeDeactivated, ct));

    Task<CampRoleDefinitionInfo?> ICampRoleService.GetDefinitionByIdAsync(Guid id, CancellationToken ct) =>
        WithInnerRolesAsync(inner => inner.GetDefinitionByIdAsync(id, ct));

    Task<CampRoleDefinitionInfo?> ICampRoleService.GetDefinitionBySlugAsync(string slug, CancellationToken ct) =>
        WithInnerRolesAsync(inner => inner.GetDefinitionBySlugAsync(slug, ct));

    string ICampRoleService.BuildGroupKey(int year, string slug)
    {
        using var scope = scopeFactory.CreateScope();
        return scope.ServiceProvider.GetRequiredKeyedService<ICampRoleService>(InnerServiceKey)
            .BuildGroupKey(year, slug);
    }

    Task<CampRoleDrillDownData?> ICampRoleService.BuildDrillDownAsync(
        Guid roleDefinitionId, Guid eventSettingsId, CancellationToken ct) =>
        WithInnerRolesAsync(inner => inner.BuildDrillDownAsync(roleDefinitionId, eventSettingsId, ct));

    // A new definition has no assignments yet, so nothing cached changes.
    Task<CampAdminMutationResult> ICampRoleService.CreateDefinitionAsync(
        CampRoleDefinitionInput input, CancellationToken ct) =>
        WithInnerRolesAsync(inner => inner.CreateDefinitionAsync(input, ct));

    // Name/SortOrder are baked into the role projection of every camp that assigns the
    // definition, and (de)activation drops or restores it there: no single camp to target.
    Task<UpdateCampRoleDefinitionResult> ICampRoleService.UpdateDefinitionAsync(
        Guid id, CampRoleDefinitionInput input, CancellationToken ct) =>
        MutateRolesAsync(
            inner => inner.UpdateDefinitionAsync(id, input, ct),
            result => result.Status == UpdateCampRoleDefinitionStatus.Updated);

    Task<bool> ICampRoleService.DeactivateDefinitionAsync(Guid id, CancellationToken ct) =>
        MutateRolesAsync(inner => inner.DeactivateDefinitionAsync(id, ct), changed => changed);

    Task<bool> ICampRoleService.ReactivateDefinitionAsync(Guid id, CancellationToken ct) =>
        MutateRolesAsync(inner => inner.ReactivateDefinitionAsync(id, ct), changed => changed);

    Task<CampRolesPanelData> ICampRoleService.BuildPanelAsync(Guid campSeasonId, CancellationToken ct) =>
        WithInnerRolesAsync(inner => inner.BuildPanelAsync(campSeasonId, ct));

    Task<AssignCampRoleOutcome> ICampRoleService.AssignAsync(
        Guid campSeasonId, Guid roleDefinitionId, Guid campMemberId, CancellationToken ct, Guid? addUserId) =>
        MutateRolesAsync(
            inner => inner.AssignAsync(campSeasonId, roleDefinitionId, campMemberId, ct, addUserId),
            outcome => outcome == AssignCampRoleOutcome.Assigned);

    Task<CampRoleAssignmentInfo?> ICampRoleService.GetAssignmentByIdAsync(Guid assignmentId, CancellationToken ct) =>
        WithInnerRolesAsync(inner => inner.GetAssignmentByIdAsync(assignmentId, ct));

    Task<bool> ICampRoleService.UnassignAsync(Guid assignmentId, CancellationToken ct) =>
        MutateRolesAsync(inner => inner.UnassignAsync(assignmentId, ct), deleted => deleted);

    Task<IReadOnlyDictionary<Guid, IReadOnlyList<CampDirectoryRoleSummary>>>
        ICampRoleService.GetDirectoryRoleSummariesAsync(Guid eventSettingsId, CancellationToken ct) =>
        WithInnerRolesAsync(inner => inner.GetDirectoryRoleSummariesAsync(eventSettingsId, ct));

    Task<CampComplianceMatrixData?> ICampRoleService.BuildComplianceMatrixAsync(Guid eventSettingsId, CancellationToken ct) =>
        WithInnerRolesAsync(inner => inner.BuildComplianceMatrixAsync(eventSettingsId, ct));

    // Seeding creates definitions only; no assignment, so nothing cached changes.
    Task<int> ICampRoleService.SeedSystemRolesAsync(CancellationToken ct) =>
        WithInnerRolesAsync(inner => inner.SeedSystemRolesAsync(ct));

    Task<IReadOnlyList<CampSpecialRole>> ICampRoleService.GetMissingSpecialRolesAsync(CancellationToken ct) =>
        WithInnerRolesAsync(inner => inner.GetMissingSpecialRolesAsync(ct));

    // IUserDataContributor — erasure empties the rosters the projection carries. The user's
    // camps span an unbounded set and the delete does not hand back their ids: RefreshAll.

    public IReadOnlyDictionary<string, string?> ErasureDeclaration => CampService.Erasure;

    public Task<IReadOnlyList<UserDataSlice>> ContributeForUserAsync(Guid userId, CancellationToken ct) =>
        WithInnerAsync(inner => inner.ContributeForUserAsync(userId, ct));

    public Task EraseForUserAsync(Guid userId, CancellationToken ct) =>
        MutateAsync(async () =>
        {
            await WithInnerAsync(inner => inner.EraseForUserAsync(userId, ct));
            RefreshAll();
        });

    // Per-camp precision is aspirational: every invalidation drops the whole projection. campId feeds the debug log
    // and keeps call sites naming the changed camp.
    private void InvalidateCamp(Guid campId)
    {
        logger.LogDebug("CampInfo invalidate campId={CampId}", campId);
        RefreshAll();
    }

    private async Task InvalidateSettingsAsync(CancellationToken ct)
    {
        await _settingsLock.WaitAsync(ct);
        try
        {
            _settings = null;
        }
        finally
        {
            _settingsLock.Release();
        }
    }

    /// <summary>
    /// Discovers camps in PublicYear ∪ OpenSeasons ∪ currentYear, then caches their full history.
    /// </summary>
    protected override async Task WarmAllAsync(Action<Guid, CampInfo> publish, CancellationToken ct)
    {
        var settings = await GetSettingsAsync(ct);
        var years = new HashSet<int>();
        years.Add(settings.PublicYear);
        foreach (var y in settings.OpenSeasons) years.Add(y);
        years.Add(clock.GetCurrentInstant().InUtc().Year);

        var campIds = new HashSet<Guid>();
        foreach (var year in years)
        {
            var camps = await WithInnerAsync(inner => inner.GetCampsForYearAsync(year, ct));
            foreach (var camp in camps)
            {
                campIds.Add(camp.Id);
            }
        }

        foreach (var campId in campIds)
        {
            // Slug/id reads also authorize leads from earlier seasons. A year-filtered
            // projection cannot serve as the canonical camp, even on a warm cache hit.
            var camp = await WithInnerAsync(inner => inner.GetCampByIdAsync(campId, ct));
            if (camp is not null) publish(campId, camp);
        }

        _warmYears = years;
    }

    /// <summary>Drop the dict; next read triggers a fresh <see cref="WarmAllAsync"/>.</summary>
    private void RefreshAll()
    {
        // Drop _warmYears too so cold-year requests fall back, not read empty dict.
        _warmYears = null;
        Clear();
    }

    private async Task<CampSettingsInfo> LoadSettingsAsync(CancellationToken ct)
    {
        await _settingsLock.WaitAsync(ct);
        try
        {
            if (_settings is not null) return _settings;
            var version = Volatile.Read(ref _settingsVersion);
            var loaded = await WithInnerAsync(inner => inner.GetSettingsAsync(ct));
            if (version == Volatile.Read(ref _settingsVersion))
                _settings = loaded;
            return loaded;
        }
        finally
        {
            _settingsLock.Release();
        }
    }

    private async Task InvalidateBySeasonAsync(Guid seasonId, CancellationToken ct)
    {
        foreach (var camp in Values)
        {
            if (camp.Seasons.Any(s => s.Id == seasonId))
            {
                InvalidateCamp(camp.Id);
                return;
            }
        }
        var season = await WithInnerAsync(inner => inner.GetCampSeasonByIdAsync(seasonId, ct));
        if (season is not null)
            InvalidateCamp(season.CampId);
    }

    // Writes and their invalidation can fail after committing. Clear both cache shapes
    // before propagating the original failure; cleanup must survive request cancellation.
    private async Task<T> MutateAsync<T>(Func<Task<T>> mutation)
    {
        try
        {
            return await mutation();
        }
        catch
        {
            RefreshAll();
            await InvalidateSettingsAsync(CancellationToken.None);
            throw;
        }
    }

    private Task MutateAsync(Func<Task> mutation) =>
        MutateAsync(async () =>
        {
            await mutation();
            return true;
        });

    private async Task<T> WithInnerAsync<T>(Func<ICampManagement, Task<T>> work)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var inner = scope.ServiceProvider.GetRequiredKeyedService<ICampManagement>(InnerServiceKey);
        return await work(inner);
    }

    private async Task WithInnerAsync(Func<ICampManagement, Task> work)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var inner = scope.ServiceProvider.GetRequiredKeyedService<ICampManagement>(InnerServiceKey);
        await work(inner);
    }

    private async Task WithInnerMergeAsync(Func<IUserMerge, Task> work)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var inner = scope.ServiceProvider.GetRequiredKeyedService<IUserMerge>(InnerServiceKey);
        await work(inner);
    }

    private async Task<T> WithInnerRolesAsync<T>(Func<ICampRoleService, Task<T>> work)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var inner = scope.ServiceProvider.GetRequiredKeyedService<ICampRoleService>(InnerServiceKey);
        return await work(inner);
    }

    // Drops the projection after a role write that changed something.
    private Task<T> MutateRolesAsync<T>(Func<ICampRoleService, Task<T>> write, Func<T, bool> changed) =>
        MutateAsync(async () =>
        {
            var result = await WithInnerRolesAsync(write);
            if (changed(result)) RefreshAll();
            return result;
        });
    // Leaf carves: pass-throughs, since a decorator may not reach the repository itself.

    /// <inheritdoc />
    public Task<IReadOnlyList<Guid>> GetActiveLeadUserIdsAsync(CancellationToken cancellationToken = default) =>
        WithInnerLeadDirectoryAsync(inner => inner.GetActiveLeadUserIdsAsync(cancellationToken));

    /// <inheritdoc />
    public Task<bool> IsLeadAnywhereAsync(Guid userId, CancellationToken cancellationToken = default) =>
        WithInnerLeadDirectoryAsync(inner => inner.IsLeadAnywhereAsync(userId, cancellationToken));

    /// <summary>The dev seeders act for named people, so these go to the inner service's actor-taking writes.</summary>
    async Task<Guid> ICampSeeding.CreateCampForSeedAsync(
        Guid createdByUserId, string name, string contactEmail, string contactPhone,
        bool isSwissCamp, int timesAtNowhere, CampSeasonData seasonData, Guid eventSettingsId,
        CancellationToken cancellationToken) =>
        await MutateAsync(async () =>
        {
            var campId = await WithInnerAsync(inner => ((ICampSeeding)inner).CreateCampForSeedAsync(
                createdByUserId, name, contactEmail, contactPhone, isSwissCamp, timesAtNowhere, seasonData,
                eventSettingsId, cancellationToken));
            InvalidateCamp(campId);
            return campId;
        });

    /// <inheritdoc />
    Task ICampSeeding.OptInToSeasonAsync(Guid campId, Guid eventSettingsId, CancellationToken cancellationToken) =>
        MutateAsync(async () =>
        {
            await WithInnerAsync(inner => ((ICampSeeding)inner).OptInToSeasonAsync(campId, eventSettingsId, cancellationToken));
            InvalidateCamp(campId);
        });

    /// <inheritdoc />
    Task ICampSeeding.ApproveSeasonAsync(Guid seasonId, Guid reviewedByUserId, string? notes, CancellationToken cancellationToken) =>
        MutateAsync(async () =>
        {
            await WithInnerAsync(inner => ((ICampSeeding)inner).ApproveSeasonAsync(seasonId, reviewedByUserId, notes, cancellationToken));
            await InvalidateBySeasonAsync(seasonId, cancellationToken);
        });

    /// <inheritdoc />
    Task ICampSeeding.AddMemberWithRoleAsync(
        Guid campId, Guid roleDefinitionId, Guid userId, Guid actorUserId,
        CancellationToken cancellationToken) =>
        MutateAsync(async () =>
        {
            await WithInnerAsync(inner => ((ICampSeeding)inner).AddMemberWithRoleAsync(
                campId, roleDefinitionId, userId, actorUserId, cancellationToken));
            RefreshAll();
        });

    private async Task<T> WithInnerLeadDirectoryAsync<T>(Func<ICampLeadDirectory, Task<T>> work)
    {
        using var scope = scopeFactory.CreateScope();
        var inner = scope.ServiceProvider.GetRequiredKeyedService<ICampManagement>(InnerServiceKey);
        return await work((ICampLeadDirectory)inner);
    }


}
