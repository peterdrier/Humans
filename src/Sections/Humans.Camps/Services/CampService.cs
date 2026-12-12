using System.Globalization;
using Humans.Audit.Contracts;
using Humans.EarlyEntry.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Notifications.Contracts;
using Humans.Settings.Contracts;
using Humans.Base.Enums;
using NodaTime;
using Humans.Tickets.Contracts;
using Humans.Users.Contracts;

using Humans.Teams.Contracts;
using System.Transactions;
using System.Resources;

namespace Humans.Camps.Services;

internal sealed class CampService : ICampManagement, ICampLeadDirectory, ICampSeeding, IUserMerge
{
    private readonly ICampRepository _repo;
    private readonly ISettingsService _settingsService;
    private readonly IClock _clock;

    private readonly IUserService _userService;

    private readonly ISystemTeamSync _systemTeamSync;

    private readonly IAuditLogService _auditLog;

    private readonly IFileStorage _fileStorage;

    private readonly ILogger<CampService> _logger;

    private readonly ITicketService _tickets;

    private readonly Lazy<ICampRoleAssignment> _campRoleService;

    // Lazy: a listener may inject ICampService, closing the cycle.
    private readonly Lazy<IEnumerable<ICampDeletionListener>> _deletionListeners;

    private readonly INotificationEmitter _notificationEmitter;

    private readonly CampCaller _caller;

    public CampService(
        ICampRepository repo,
        IAuditLogService auditLog,
        ISystemTeamSync systemTeamSync,
        IFileStorage fileStorage,
        INotificationEmitter notificationEmitter,
        Lazy<ICampRoleAssignment> campRoleService,
        Lazy<IEnumerable<ICampDeletionListener>> deletionListeners,
        IUserService userService,
        ITicketService tickets,
        ISettingsService settingsService,
        CampCaller caller,
        IClock clock,
        ILogger<CampService> logger)
    {
        _caller = caller;
        _notificationEmitter = notificationEmitter;
        _deletionListeners = deletionListeners;
        _campRoleService = campRoleService;
        _tickets = tickets;
        _logger = logger;
        _fileStorage = fileStorage;
        _auditLog = auditLog;
        _systemTeamSync = systemTeamSync;
        _userService = userService;
        _repo = repo;
        _settingsService = settingsService;
        _clock = clock;
    }

    async Task<Guid> ICampSeeding.CreateCampForSeedAsync(
        Guid createdByUserId, string name, string contactEmail, string contactPhone,
        bool isSwissCamp, int timesAtNowhere, CampSeasonData seasonData, Guid eventSettingsId,
        CancellationToken cancellationToken)
    {
        var camp = await CreateCampCoreAsync(
            createdByUserId, name, contactEmail, contactPhone,
            webOrSocialUrl: null, links: [], isSwissCamp, timesAtNowhere,
            seasonData, historicalNames: [], eventSettingsId, cancellationToken);
        return camp.Value?.Id ?? throw new InvalidOperationException("Camp seed registration was refused.");
    }

    async Task ICampSeeding.OptInToSeasonAsync(Guid campId, Guid eventSettingsId, CancellationToken cancellationToken)
    {
        var result = await OptInToSeasonCoreAsync(campId, eventSettingsId, actorUserId: null, cancellationToken);
        if (result.ErrorKey is not null) throw new InvalidOperationException("Camp seed season opt-in was refused.");
    }

    async Task ICampSeeding.ApproveSeasonAsync(Guid seasonId, Guid reviewedByUserId, string? notes, CancellationToken cancellationToken)
    {
        var result = await ApproveSeasonCoreAsync(seasonId, reviewedByUserId, notes, cancellationToken);
        if (!result.Succeeded) throw new InvalidOperationException(result.ErrorMessage);
    }

    async Task ICampSeeding.AddMemberWithRoleAsync(
        Guid campId, Guid roleDefinitionId, Guid userId, Guid actorUserId,
        CancellationToken cancellationToken) =>
        await AddMemberWithRoleCoreAsync(campId, roleDefinitionId, userId, actorUserId, cancellationToken);

    public async Task<IReadOnlyList<CampInfo>> GetCampsForEventAsync(
        Guid eventSettingsId, CancellationToken cancellationToken = default)
    {
        var targetEvent = (await GetRegistrationByEventAsync(cancellationToken))
            .FirstOrDefault(r => r.EventSettingsId == eventSettingsId);
        return targetEvent is null
            ? []
            : FilterToEvent(await GetCampsForYearAsync(targetEvent.Year, cancellationToken), eventSettingsId);
    }

    /// <summary>Camps with a season for the event, each carrying only that season.</summary>
    internal static IReadOnlyList<CampInfo> FilterToEvent(IEnumerable<CampInfo> camps, Guid eventSettingsId) =>
        [.. camps
            .Where(camp => camp.Seasons.Any(s => s.EventSettingsId == eventSettingsId))
            .Select(camp => camp with { Seasons = [.. camp.Seasons.Where(s => s.EventSettingsId == eventSettingsId)] })];

    public async Task<CampUserInfo> GetCampUserInfoAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var settings = await GetSettingsAsync(cancellationToken);
        if (settings.ActiveEvent is not { } activeEvent)
        {
            return CampUserInfo.None;
        }

        var camps = await GetCampsForYearAsync(activeEvent.Year, cancellationToken);
        return CampUserInfo.Resolve(camps, activeEvent.EventSettingsId, userId);
    }

    public async Task<CampSettingsInfo> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        _ = await _repo.GetSettingsReadOnlyAsync(cancellationToken)
            ?? throw new InvalidOperationException("Camp settings not found.");

        var registration = await GetRegistrationByEventAsync(cancellationToken);
        var openYears = registration.Where(r => r.RegistrationOpen).Select(r => r.Year)
            .Distinct()
            .ToList();
        var (activeYear, activeEventId) = GetActiveEvent();
        var info = new CampSettingsInfo(activeYear, openYears)
        {
            ActiveEventSettingsId = activeEventId,
            Events = registration,
        };
        var openEvents = info.OpenEvents;
        if (openEvents.Count == 0)
        {
            return info;
        }

        var lockDates = await _repo.GetNameLockDatesAsync(
            openEvents.Select(e => e.Year).Distinct().ToList(), cancellationToken);
        var nameLockDates = new Dictionary<Guid, LocalDate?>();
        foreach (var openEvent in openEvents)
        {
            var ofEvent = lockDates
                .Where(r => r.EventSettingsId == openEvent.EventSettingsId)
                .ToList();
            if (ofEvent.Count > 0)
                nameLockDates[openEvent.EventSettingsId] = ofEvent.Max(r => r.LockDate);
        }

        return info with { NameLockDates = nameLockDates };
    }

    public async Task<IReadOnlyList<EarlyEntryGrant>> GetEarlyEntriesAsync(CancellationToken ct)
    {
        var activeEvent = _settingsService.GetActiveEventSettings();
        if (activeEvent?.EarlyEntryStartOffset is not { } offset)
        {
            return [];
        }

        var eeStartDate = activeEvent.GateOpeningDate.PlusDays(offset);
        var camps = await GetCampsForEventAsync(activeEvent.Id, ct);
        var visible = await GetVisibleCampingAsync(activeEvent.Id, ct);
        return camps
            .SelectMany(camp => camp.Seasons)
            .SelectMany(season => season.ActiveMembers
                .Where(member => member.HasEarlyEntry)
                .Select(member => new EarlyEntryGrant(
                    member.UserId,
                    eeStartDate,
                    visible.GetValueOrDefault(member.UserId)?.CampId == season.CampId
                        ? $"Camp: {season.Name}" : "Camp")))
            .ToList();
    }

    public (int Year, Guid? EventSettingsId) GetActiveEvent()
    {
        var activeEvent = _settingsService.GetActiveEventSettings();
        return (activeEvent?.Year > 0 ? activeEvent.Year : _clock.GetCurrentInstant().InUtc().Year, activeEvent?.Id);
    }

    // Served from the cached snapshot in CachingCampService: search must never hit the DB, so reaching the inner
    // service means a DI mistake.
    public Task<IReadOnlyList<CampSearchHit>> SearchAsync(
        string query, int max,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException(
            "Camp search runs against the cached CampInfo snapshot in CachingCampService. " +
            "If this is being called on the inner CampService it indicates a DI registration " +
            "mistake — ICampService must resolve to the caching decorator.");

    /// <inheritdoc />
    public Task<IReadOnlyList<Guid>> GetActiveLeadUserIdsAsync(CancellationToken cancellationToken = default) =>
        _repo.GetActiveLeadUserIdsAsync(cancellationToken);

    /// <inheritdoc />
    public Task<bool> IsLeadAnywhereAsync(Guid userId, CancellationToken cancellationToken = default) =>
        _repo.IsLeadAnywhereAsync(userId, cancellationToken);

    /// <summary>GDPR export JSON key for this contributor's data.</summary>
    internal const string CampRoleAssignments = "CampRoleAssignments";
    internal const string CampMemberships = "CampMemberships";
    internal const string CampingPlans = "CampingPlans";

    public async Task ReassignAsync(Guid sourceUserId, Guid targetUserId, Guid actorUserId, Instant updatedAt,
        CancellationToken ct)
    {
        // Called from AccountMergeService.MergeAsync's ordered fan-out; must stay idempotent.
        await _repo.ReassignMembershipsToUserAsync(sourceUserId, targetUserId, ct);

        // Lead moves change Barrio Leads team membership for both users.
        await _systemTeamSync.SyncMembershipForUserAsync(sourceUserId, SystemTeamType.BarrioLeads, ct);
        await _systemTeamSync.SyncMembershipForUserAsync(targetUserId, SystemTeamType.BarrioLeads, ct);
    }

    public async Task<IReadOnlyList<UserDataSlice>> ContributeForUserAsync(Guid userId, CancellationToken ct)
    {
        userId = (await _userService.GetUserInfoAsync(userId, ct))?.Id ?? userId;
        var roleAssignments = await _repo.GetAllAssignmentsForUserAsync(userId, ct);

        var shapedRoles = roleAssignments.Select(a => new
        {
            CampSlug = a.CampSeason.Camp.Slug,
            SeasonYear = a.CampSeason.Year,
            RoleName = a.Definition.Name,
            AssignedAt = a.AssignedAt.ToIso8601(),
            a.AssignedByUserId
        }).ToList();

        var memberships = await _repo.GetAllMembershipsForUserAsync(userId, ct);
        var shapedMemberships = memberships.Select(m => new
        {
            m.Id,
            m.CampSeasonId,
            CampSlug = m.CampSeason.Camp.Slug,
            SeasonYear = m.CampSeason.Year,
            Status = m.Status.ToString(),
            RequestedAt = m.RequestedAt.ToIso8601(),
            ConfirmedAt = m.ConfirmedAt?.ToIso8601(),
            m.ConfirmedByUserId,
            RemovedAt = m.RemovedAt?.ToIso8601(),
            m.RemovedByUserId,
            m.HasEarlyEntry
        }).ToList();

        var plans = await _repo.GetCampingPlansAsync(userId: userId, ct: ct);
        var answers = plans.Select(p => new
        {
            p.EventSettingsId,
            Choice = p.Choice.ToString(),
            Visibility = p.Visibility.ToString(),
            p.CampMemberId
        }).ToList();
        return [new UserDataSlice(CampRoleAssignments, shapedRoles), new UserDataSlice(CampMemberships, shapedMemberships),
            new UserDataSlice(CampingPlans, answers)];
    }

    internal static readonly IReadOnlyDictionary<string, string?> Erasure =
        new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [CampRoleAssignments] = null,
            [CampMemberships] = null,
            [CampingPlans] = null
        };

    /// <summary>
    /// Drops the user's camp memberships and every role assignment hanging off
    /// them (Camp Lead included — it is a role assignment).
    /// </summary>
    public async Task EraseForUserAsync(Guid userId, CancellationToken ct)
    {
        await _repo.DeleteCampFootprintForUserAsync(userId, ct);
        // The cached CampInfo rosters this just emptied are dropped by CachingCampService,
        // the registered IUserDataContributor, which refreshes after this returns.
    }

    public async Task<CampUpdateResult> UpdateCampAsync(
        CampUpdateInput input, CancellationToken cancellationToken = default)
    {
        var actorUserId = await _caller.RequireCampManagerAsync(input.CampId, cancellationToken);
        // Prove the season belongs to the camp before the first write: the scoped check
        // inside UpdateSeasonAsync fires only after the camp-level fields have committed,
        // which would leave a partial update behind an uninvalidated cache on failure.
        var scopedSeason = await _repo.GetSeasonByIdAsync(input.SeasonId, cancellationToken);
        if (scopedSeason is null)
        {
            return CampUpdateResult.Failure("Camps_Flash_RoleSeasonNotFound");
        }

        if (scopedSeason.CampId != input.CampId)
        {
            return CampUpdateResult.Failure("Camps_Flash_SeasonWrongCamp");
        }

        var updated = await _repo.UpdateCampFieldsAsync(
            input.CampId,
            input.ContactEmail,
            input.ContactPhone,
            input.WebOrSocialUrl,
            input.Links,
            input.IsSwissCamp,
            input.TimesAtNowhere,
            input.HideHistoricalNames,
            _clock.GetCurrentInstant(),
            cancellationToken);

        if (!updated)
        {
            return CampUpdateResult.Failure("Camps_Flash_CampNotFound");
        }

        await _auditLog.LogAsync(
            CampsAuditActions.CampUpdated, nameof(Camp), input.CampId,
            $"Updated camp {input.CampId}",
            actorUserId);

        var seasonUpdate = await UpdateSeasonAsync(input.CampId, input.SeasonId, input.SeasonData, cancellationToken);
        if (!seasonUpdate.Succeeded) return seasonUpdate;

        var currentSeason = await _repo.GetSeasonByIdAsync(input.SeasonId, cancellationToken);
        if (currentSeason is null) return CampUpdateResult.Failure("Camps_Flash_RoleSeasonNotFound");

        if (!string.Equals(currentSeason.Name, input.SeasonName, StringComparison.Ordinal))
        {
            var today = _clock.GetCurrentInstant().InUtc().Date;
            var nameLocked = currentSeason.NameLockDate.HasValue && today >= currentSeason.NameLockDate.Value;
            if (!nameLocked)
            {
                var nameUpdate = await ChangeSeasonNameAsync(input.CampId, currentSeason.Id, input.SeasonName, actorUserId, cancellationToken);
                if (!nameUpdate.Succeeded) return nameUpdate;
            }
        }

        return CampUpdateResult.Success();
    }

    public async Task<CampUpdateResult> AddHistoricalNameAsync(
        Guid campId, string name, CancellationToken cancellationToken = default)
    {
        var actorUserId = await _caller.RequireCampManagerAsync(campId, cancellationToken);
        if (string.IsNullOrWhiteSpace(name))
            return CampUpdateResult.Failure("Camps_Flash_NameRequired");
        name = name.Trim();
        if (name.Length > MaxHistoricalNameLength)
            return CampUpdateResult.Failure("Camps_Validation_HistoricalNameLength");

        var entry = new CampHistoricalName
        {
            Id = Guid.NewGuid(),
            CampId = campId,
            Name = name,
            Source = CampNameSource.Manual,
            CreatedAt = _clock.GetCurrentInstant()
        };

        await _repo.AddHistoricalNameAsync(entry, cancellationToken);
        await _auditLog.LogAsync(
            CampsAuditActions.CampHistoricalNameAdded, nameof(CampHistoricalName), entry.Id,
            $"Added historical name '{name}'", actorUserId,
            targetId: campId, targetType: nameof(Camp));
        return CampUpdateResult.Success();
    }

    public async Task<CampUpdateResult> RemoveHistoricalNameAsync(
        Guid scopedCampId, Guid historicalNameId, CancellationToken cancellationToken = default)
    {
        var actorUserId = await _caller.RequireCampManagerAsync(scopedCampId, cancellationToken);
        var camp = await _repo.GetByIdAsync(scopedCampId, cancellationToken);
        if (camp is null) return CampUpdateResult.Failure("Camps_Flash_CampNotFound");
        var entry = camp.HistoricalNames.FirstOrDefault(n => n.Id == historicalNameId);
        if (entry is null)
        {
            return CampUpdateResult.Failure("Camps_Flash_HistoricalNameWrongCamp");
        }

        var removed = await _repo.RemoveHistoricalNameAsync(historicalNameId, cancellationToken);
        if (!removed)
        {
            return CampUpdateResult.Failure("Camps_Flash_HistoricalNameNotFound");
        }
        await _auditLog.LogAsync(
            CampsAuditActions.CampHistoricalNameRemoved, nameof(CampHistoricalName), historicalNameId,
            $"Removed historical name '{entry.Name}'", actorUserId,
            targetId: scopedCampId, targetType: nameof(Camp));
        return CampUpdateResult.Success();
    }

    private static readonly HashSet<string> AllowedImageContentTypes =
        new(StringComparer.OrdinalIgnoreCase) { "image/jpeg", "image/png", "image/webp" };
    private static readonly HashSet<string> AllowedImageExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".webp" };
    private const int MaxImageFileNameLength = 256;

    public async Task<CampUpdateResult> UploadImageAsync(
        Guid campId, Stream fileStream, string fileName, string contentType, long length, CancellationToken cancellationToken = default)
    {
        var actorUserId = await _caller.RequireCampManagerAsync(campId, cancellationToken);
        var imageCount = await _repo.CountImagesAsync(campId, cancellationToken);
        if (imageCount >= 5)
        {
            return CampUpdateResult.Failure("Camps_Validation_ImageCount");
        }

        if (!AllowedImageContentTypes.Contains(contentType))
        {
            return CampUpdateResult.Failure("Camps_Validation_ImageType");
        }

        if (length > 10 * 1024 * 1024)
        {
            return CampUpdateResult.Failure("Camps_Validation_ImageSize");
        }

        // Security: extension whitelist prevents image/jpeg + .html (static middleware would serve as HTML).
        fileName = fileName.Split('/', '\\').Last();
        if (fileName.Length > MaxImageFileNameLength)
            return CampUpdateResult.Failure("Camps_Validation_ImageFilenameLength");

        var ext = Path.GetExtension(fileName);
        if (!AllowedImageExtensions.Contains(ext))
        {
            return CampUpdateResult.Failure("Camps_Validation_ImageExtension");
        }
        var storageKey = $"uploads/camps/{campId}/{Guid.NewGuid()}{ext}";
        await _fileStorage.SaveAsync(storageKey, fileStream, cancellationToken);

        var image = new CampImage
        {
            Id = Guid.NewGuid(),
            CampId = campId,
            FileName = fileName,
            StoragePath = storageKey,
            ContentType = contentType,
            UploadedAt = _clock.GetCurrentInstant()
        };

        try
        {
            await _repo.AddImageAsync(image, cancellationToken);
        }
        catch
        {
            var step = "check whether the save committed for";
            try
            {
                // A failed save may have committed: only remove an unreferenced file.
                if (await _repo.GetImageForMutationAsync(image.Id, CancellationToken.None) is null)
                {
                    step = "delete the file of";
                    await _fileStorage.DeleteAsync(storageKey, CancellationToken.None);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to {Step} camp image upload {ImageId} at {StoragePath}", step, image.Id, storageKey);
            }
            throw;
        }

        await _auditLog.LogAsync(
            CampsAuditActions.CampImageUploaded, nameof(CampImage), image.Id,
            $"Uploaded image '{fileName}'",
            actorUserId,
            targetId: campId, targetType: nameof(Camp));

        return CampUpdateResult.Success();
    }

    public async Task<CampUpdateResult> DeleteImageAsync(
        Guid scopedCampId, Guid imageId, CancellationToken cancellationToken = default)
    {
        var actorUserId = await _caller.RequireCampManagerAsync(scopedCampId, cancellationToken);
        var image = await _repo.GetImageForMutationAsync(imageId, cancellationToken);
        if (image is null) return CampUpdateResult.Failure("Camps_Flash_ImageNotFound");
        if (image.CampId != scopedCampId)
        {
            return CampUpdateResult.Failure("Camps_Flash_ImageWrongCamp");
        }

        string? deletedPath = null;
        try
        {
            var result = await _repo.DeleteImageAsync(imageId, cancellationToken);
            if (result is null) return CampUpdateResult.Failure("Camps_Flash_ImageNotFound");
            deletedPath = result.Value.StoragePath;

            await _auditLog.LogAsync(
                CampsAuditActions.CampImageDeleted, nameof(CampImage), imageId,
                $"Deleted image {imageId}",
                actorUserId,
                targetId: result.Value.CampId, targetType: nameof(Camp));

            return CampUpdateResult.Success();
        }
        finally
        {
            var step = "check whether the row is gone for";
            try
            {
                if (await _repo.GetImageForMutationAsync(imageId, CancellationToken.None) is null)
                {
                    step = "delete the file of";
                    await _fileStorage.DeleteAsync(deletedPath ?? image.StoragePath, CancellationToken.None);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Failed to {Step} camp image {ImageId} at {StoragePath}",
                    step, imageId, deletedPath ?? image.StoragePath);
            }
        }
    }

    public async Task ReorderImagesAsync(
        Guid campId, List<Guid> imageIdsInOrder, CancellationToken cancellationToken = default)
    {
        var actorUserId = await _caller.RequireCampManagerAsync(campId, cancellationToken);
        await _repo.ReorderImagesAsync(campId, imageIdsInOrder, cancellationToken);

        await _auditLog.LogAsync(
            CampsAuditActions.CampImagesReordered, nameof(Camp), campId,
            $"Requested image display order: {string.Join(", ", imageIdsInOrder)}",
            actorUserId);
    }

    /// <summary>Sole CampMember→Removed transition: role-cascade, state flip, audit. Callers own preconditions and post-effects.</summary>
    private async Task TransitionMemberToRemovedAsync(
        CampMember member,
        Guid actorUserId,
        AuditActionDefinition auditAction,
        string auditMessage,
        bool cascadeRoleAssignments,
        CancellationToken cancellationToken)
    {
        // A grant whose holder already entered the event is consumed: keep the
        // flag on the Removed row so the slot-cap count still includes it —
        // otherwise removing the member frees the slot for a second entry.
        var retainConsumedEeGrant = member.HasEarlyEntry
            && await HasEnteredEventAsync(member.UserId, member.CampSeason.EventSettingsId, cancellationToken);

        var now = _clock.GetCurrentInstant();
        member.Status = CampMemberStatus.Removed;
        member.RemovedAt = now;
        member.RemovedByUserId = actorUserId;
        member.HasEarlyEntry = retainConsumedEeGrant;
        var removedAssignments = await _repo.SaveMemberAsync(member, cancellationToken, cascadeRoleAssignments);

        if (removedAssignments > 0)
        {
            await _auditLog.LogAsync(
                CampsAuditActions.CampRoleUnassigned, nameof(CampMember), member.Id,
                $"Cascade-removed {removedAssignments} role assignment(s) for camp member.", actorUserId);
        }

        await _auditLog.LogAsync(
            auditAction, nameof(CampMember), member.Id,
            auditMessage, actorUserId,
            targetId: member.CampSeason.CampId, targetType: nameof(Camp));
    }

    public async Task<IReadOnlyList<FreeCampingResources>> GetFreeCampingAsync(CancellationToken ct = default)
    {
        var active = _settingsService.GetActiveEventSettings()?.Id;
        var settings = (await _repo.GetEventSettingsAsync(ct)).ToDictionary(s => s.EventSettingsId);
        return [.. (await _settingsService.GetAllEventSettingsAsync(ct))
            .Where(e => e.Status != EventSettingsStatus.Deleted)
            .Select(e =>
            {
                var row = settings.GetValueOrDefault(e.Id);
                return new FreeCampingResources(e.Id, e.EventName, e.Id == active,
                    row?.FreeWaterUrl, row?.FreeCampingMapUrl, row?.FreeCampingGuide);
            })];
    }

    public async Task<bool> SaveFreeCampingAsync(Guid eventSettingsId, string? freeWaterUrl,
        string? freeCampingMapUrl, string? freeCampingGuide, CancellationToken ct = default)
    {
        var actor = await _caller.RequireFreeCampingAdminAsync(ct);
        static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        static bool ValidLink(string? value) => value is null || (value.Length <= 2048
            && Uri.TryCreate(value, UriKind.Absolute, out var link)
            && string.Equals(link.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal)
            && link.UserInfo.Length == 0 && link.Host.Length > 0);

        var water = Clean(freeWaterUrl);
        var map = Clean(freeCampingMapUrl);
        var guide = Clean(freeCampingGuide);
        if (!ValidLink(water) || !ValidLink(map) || guide?.Length > 8000
            || !(await _settingsService.GetAllEventSettingsAsync(ct))
                .Any(e => e.Id == eventSettingsId && e.Status != EventSettingsStatus.Deleted))
            return false;

        if (await _repo.SaveFreeCampingAsync(eventSettingsId, water, map, guide, ct))
            await _auditLog.LogAsync(CampsAuditActions.FreeCampingUpdated, nameof(CampEventSettings), eventSettingsId,
                "Updated Free Camping resources", actor);
        return true;
    }

    public async Task<MyCampingPlan?> GetMyPlanAsync(CancellationToken ct = default)
    {
        var active = _settingsService.GetActiveEventSettings();
        if (active is null || await _caller.GetViewerAsync(ct) is not { } userId
            || !await HasTicketAsync(active.Id, userId, ct))
            return null;

        var seasons = (await GetCampsForEventAsync(active.Id, ct)).SelectMany(c => c.Seasons)
            .Where(s => s.IsPublic).ToList();
        var plan = (await _repo.GetCampingPlansAsync(active.Id, userId, ct)).SingleOrDefault();
        var selected = seasons.FirstOrDefault(s => s.Members.Any(m => m.Id == plan?.CampMemberId && m.UserId == userId));
        if (plan?.Choice == CampingChoice.Named && selected is null)
            plan = null;
        var pending = selected?.PendingMembers.Any(m => m.Id == plan?.CampMemberId) == true;
        return new MyCampingPlan(active.Id, active.EventName, plan?.Choice,
            plan?.Visibility ?? CampingVisibility.Private, selected?.CampId, pending, seasons);
    }

    private async Task<bool> HasTicketAsync(Guid eventId, Guid userId, CancellationToken ct) =>
        (await _tickets.GetParticipationsAsync(userId, ct)).Any(p => p.EventSettingsId == eventId && p.HasTicket);

    public async Task<string?> DeclareCampingAsync(Guid eventSettingsId, CampingChoice choice,
        CampingVisibility visibility, Guid? campId, CancellationToken ct = default)
    {
        if (_settingsService.GetActiveEventSettings()?.Id != eventSettingsId
            || await _caller.GetViewerAsync(ct) is not { } userId || !await HasTicketAsync(eventSettingsId, userId, ct))
            return "Camps_Plans_Ticket";
        if (!Enum.IsDefined(choice) || !Enum.IsDefined(visibility) || (choice == CampingChoice.Named && campId is null))
            return "Camps_Plans_Invalid";

        using var scope = new TransactionScope(TransactionScopeOption.Required,
            new TransactionOptions { IsolationLevel = IsolationLevel.ReadCommitted },
            TransactionScopeAsyncFlowOption.Enabled);
        var previous = (await _repo.GetCampingPlansAsync(eventSettingsId, userId, ct)).SingleOrDefault();
        var plan = new CampingPlan
        {
            Id = previous?.Id ?? Guid.NewGuid(),
            EventSettingsId = eventSettingsId,
            UserId = userId,
            Choice = choice,
            Visibility = choice == CampingChoice.Decline ? CampingVisibility.Private : visibility
        };
        if (choice == CampingChoice.Named)
        {
            var request = await RequestConfirmationAsync(campId!.Value, eventSettingsId, userId, ct);
            if (request is null) return "Camps_Plans_Invalid";
            plan.CampMemberId = request.MemberId;
        }

        if (await _repo.SaveCampingPlanAsync(plan, ct))
        {
            // Withdraw only the old unanswered request. A confirmed role or Early Entry grant is independent.
            if (previous?.CampMemberId is { } oldId && oldId != plan.CampMemberId
                && await _repo.GetMemberForOwnMutationAsync(oldId, userId, ct) is { Status: CampMemberStatus.Pending } old)
                await TransitionMemberToRemovedAsync(old, userId, CampsAuditActions.CampMemberWithdrawn,
                    "Withdrew the previous camping request", cascadeRoleAssignments: true, ct);
            await _auditLog.LogAsync(CampsAuditActions.CampingPlanUpdated, nameof(CampingPlan), plan.Id,
                "Updated camping plans", userId);
        }
        scope.Complete();
        return null;
    }

    public async Task<IReadOnlyDictionary<Guid, CampingInfo>> GetVisibleCampingAsync(
        Guid? eventSettingsId = null, CancellationToken ct = default)
    {
        var selected = eventSettingsId ?? _settingsService.GetActiveEventSettings()?.Id;
        var result = new Dictionary<Guid, CampingInfo>();
        if (selected is not { } eventId || await _caller.GetViewerAsync(ct) is not { } viewer)
            return result;
        var plans = await _repo.GetCampingPlansAsync(eventId, ct: ct);
        if (plans.Count == 0) return result;
        var seasons = (await GetCampsForEventAsync(eventId, ct)).SelectMany(c => c.Seasons).ToList();
        var managesCamps = await _caller.IsCampsAdminAsync(viewer, ct);
        var visible = FilterPlans(eventId, viewer, managesCamps,
            await _caller.CanManageFreeCampingAsync(ct), plans, seasons, await _tickets.GetAllParticipationsAsync(ct));
        var members = seasons.SelectMany(s => s.Members.Select(m => (Member: m, Season: s)))
            .ToDictionary(row => row.Member.Id);
        foreach (var plan in visible)
        {
            if (plan.CampMemberId is { } id && plan.Choice == CampingChoice.Named)
            {
                var row = members[id];
                var showRoles = viewer == plan.UserId || managesCamps || row.Season.IsLead(viewer);
                result[plan.UserId] = new CampingInfo(row.Season.CampId, row.Season.Name, showRoles ? row.Member.Roles : []);
            }
            else
                result[plan.UserId] = new CampingInfo(null, null, []);
        }
        return result;
    }

    /// <summary>
    /// Community and profile displays only. The lead's confirmation queue handles pending requests separately.
    /// Resolve the attendance and membership again on each read so a transfer or withdrawal ends sharing.
    /// </summary>
    internal static IReadOnlyList<CampingPlan> FilterPlans(
        Guid eventId, Guid? viewerId, bool managesCamps, bool managesFreeCamping,
        IReadOnlyList<CampingPlan> plans, IReadOnlyList<CampSeasonInfo> seasons,
        IReadOnlyList<EventParticipationInfo> participation)
    {
        if (viewerId is not { } viewer) return [];

        var ticketHolders = participation.Where(p => p.EventSettingsId == eventId && p.HasTicket)
            .Select(p => p.UserId).ToHashSet();
        var current = plans.Where(p => p.EventSettingsId == eventId && ticketHolders.Contains(p.UserId)).ToList();
        var freeCamper = current.Any(p => p.UserId == viewer && p.Choice == CampingChoice.Free);
        var confirmed = seasons.Where(s => s.EventSettingsId == eventId && s.IsPublic)
            .SelectMany(s => s.ActiveMembers.Select(m => (Member: m, Season: s)))
            .ToDictionary(row => row.Member.Id);

        var visible = new List<CampingPlan>();
        foreach (var plan in current)
        {
            bool sameGroup;
            bool manages;
            if (plan.Choice == CampingChoice.Free)
            {
                sameGroup = freeCamper;
                manages = managesFreeCamping;
            }
            else if (plan.Choice == CampingChoice.Named && plan.CampMemberId is { } memberId
                && confirmed.TryGetValue(memberId, out var row) && row.Member.UserId == plan.UserId)
            {
                sameGroup = row.Season.Members.Any(m => m.UserId == viewer && m.Status == CampMemberStatus.Active);
                manages = managesCamps || row.Season.IsLead(viewer);
            }
            else
            {
                continue;
            }

            if (viewer == plan.UserId || manages || plan.Visibility == CampingVisibility.Everyone
                || (plan.Visibility == CampingVisibility.Group && sameGroup))
                visible.Add(plan);
        }
        return visible;
    }

    public async Task<CampMemberRequestResult> RequestCampMembershipAsync(
        Guid campId, CancellationToken cancellationToken = default)
    {
        var userId = _caller.RequireUserId();
        var activeEventId = (_settingsService.GetActiveEventSettings())?.Id;
        var insert = await RequestConfirmationAsync(campId, activeEventId, userId, cancellationToken);
        return insert?.Outcome switch
        {
            null => new CampMemberRequestResult("Camps_Flash_RequestNoOpenSeason", CampMemberRequestNoticeLevel.Error),
            CampMemberInsertOutcome.Created =>
                new CampMemberRequestResult("Camps_Flash_RequestCreated", CampMemberRequestNoticeLevel.Success),
            CampMemberInsertOutcome.AlreadyActive =>
                new CampMemberRequestResult("Camps_Flash_RequestAlreadyActive", CampMemberRequestNoticeLevel.Info),
            _ => new CampMemberRequestResult("Camps_Flash_RequestAlreadyPending", CampMemberRequestNoticeLevel.Info)
        };
    }

    private async Task<CampMemberInsertResult?> RequestConfirmationAsync(
        Guid campId, Guid? activeEventId, Guid userId, CancellationToken cancellationToken)
    {
        var camp = await _repo.GetByIdAsync(campId, cancellationToken);
        // Active AND Full both accept requests — Full is an informational label the lead
        // sets to say "we look full," not an enforcement gate. Humans doesn't yet know
        // everyone actually in the camp, so people still need to be able to request/join.
        var season = camp?.Seasons.FirstOrDefault(s =>
            activeEventId is not null
            && s.EventSettingsId == activeEventId
            && (s.Status == CampSeasonStatus.Active || s.Status == CampSeasonStatus.Full));
        if (season is null) return null;

        var now = _clock.GetCurrentInstant();
        var insert = await _repo.RequestMembershipAsync(season.Id, userId, now, cancellationToken);

        if (insert.Outcome == CampMemberInsertOutcome.Created)
        {
            await _auditLog.LogAsync(
                CampsAuditActions.CampMemberRequested, nameof(CampMember), insert.MemberId,
                $"Requested membership in camp season {season.Year}",
                userId,
                targetId: campId, targetType: nameof(Camp));
        }

        return insert;
    }

    public async Task<CampMembershipMutationResult> ApproveCampMemberAsync(
        Guid scopedCampId, Guid campMemberId,
        CancellationToken cancellationToken = default)
    {
        var approvedByUserId = await _caller.RequireCampManagerAsync(scopedCampId, cancellationToken);
        var member = await _repo.GetMemberForCampMutationAsync(campMemberId, scopedCampId, cancellationToken);
        if (member is null) return CampMembershipMutationResult.Failure("Camps_Flash_RoleMemberNotFound");

        if (member.Status != CampMemberStatus.Pending)
        {
            return CampMembershipMutationResult.Failure("Camps_Flash_ApproveRequiresPending");
        }

        var now = _clock.GetCurrentInstant();
        member.Status = CampMemberStatus.Active;
        member.ConfirmedAt = now;
        member.ConfirmedByUserId = approvedByUserId;
        await _repo.SaveMemberAsync(member, cancellationToken);

        await _auditLog.LogAsync(
            CampsAuditActions.CampMemberApproved, nameof(CampMember), member.Id,
            $"Approved camp membership for season {member.CampSeason.Year}",
            approvedByUserId,
            targetId: scopedCampId, targetType: nameof(Camp));

        await NotifyDecisionAsync(scopedCampId, member.CampSeasonId, member.UserId, member.Id, approved: true);
        return CampMembershipMutationResult.Success();
    }

    public async Task<CampMembershipMutationResult> RejectCampMemberAsync(
        Guid scopedCampId, Guid campMemberId,
        CancellationToken cancellationToken = default)
    {
        var rejectedByUserId = await _caller.RequireCampManagerAsync(scopedCampId, cancellationToken);
        var member = await _repo.GetMemberForCampMutationAsync(campMemberId, scopedCampId, cancellationToken);
        if (member is null) return CampMembershipMutationResult.Failure("Camps_Flash_RoleMemberNotFound");

        if (member.Status != CampMemberStatus.Pending)
            return CampMembershipMutationResult.Failure("Camps_Flash_RejectRequiresPending");

        var requesterUserId = member.UserId;
        var seasonId = member.CampSeasonId;

        await TransitionMemberToRemovedAsync(
            member, rejectedByUserId,
            CampsAuditActions.CampMemberRejected,
            $"Rejected camp membership request for season {member.CampSeason.Year}",
            cascadeRoleAssignments: false,
            cancellationToken);

        await NotifyDecisionAsync(scopedCampId, seasonId, requesterUserId, member.Id, approved: false);
        return CampMembershipMutationResult.Success();
    }

    public async Task<CampMembershipMutationResult> RemoveCampMemberAsync(
        Guid scopedCampId, Guid campMemberId,
        CancellationToken cancellationToken = default)
    {
        var removedByUserId = await _caller.RequireCampManagerAsync(scopedCampId, cancellationToken);
        var member = await _repo.GetMemberForCampMutationAsync(campMemberId, scopedCampId, cancellationToken);
        if (member is null) return CampMembershipMutationResult.Failure("Camps_Flash_RoleMemberNotFound");

        if (member.Status != CampMemberStatus.Active)
            return CampMembershipMutationResult.Failure("Camps_Flash_RemoveRequiresActive");

        await TransitionMemberToRemovedAsync(
            member, removedByUserId,
            CampsAuditActions.CampMemberRemoved,
            $"Removed camp member from season {member.CampSeason.Year}",
            cascadeRoleAssignments: true,
            cancellationToken);
        return CampMembershipMutationResult.Success();
    }

    private async Task<Guid?> EnsureActiveCampMemberAsync(Guid campSeasonId, Guid userId, Guid actorUserId, CancellationToken cancellationToken = default)
    {
        var user = await _userService.GetUserInfoAsync(userId, cancellationToken);
        if (user is null)
            return null;
        // Merge aliases identify the survivor; never create a new footprint on the archived account.
        userId = user.Id;
        var now = _clock.GetCurrentInstant();
        var result = await _repo.AddActiveMembershipAsync(campSeasonId, userId, now, actorUserId, cancellationToken);

        if (result.Outcome != CampMemberInsertOutcome.AlreadyActive)
        {
            await _auditLog.LogAsync(
                CampsAuditActions.CampMemberAddedByLead,
                nameof(CampMember), result.MemberId,
                "Lead added human as active camp member.",
                actorUserId,
                targetId: userId, targetType: AuditSubjectTypes.User);
        }

        return result.MemberId;
    }

    /// <summary>The camp's Active or Full season for the event (the active event when null).</summary>
    private async Task<CampSeason?> FindOpenSeasonAsync(
        Guid campId, Guid? eventSettingsId, CancellationToken cancellationToken)
    {
        var targetEventId = eventSettingsId
            ?? (_settingsService.GetActiveEventSettings())?.Id;
        if (targetEventId is null)
            return null;
        var camp = await _repo.GetByIdAsync(campId, cancellationToken);
        // Full is informational only: it must not block camp management.
        return camp?.Seasons.FirstOrDefault(s => s.EventSettingsId == targetEventId
            && s.Status is CampSeasonStatus.Active or CampSeasonStatus.Full);
    }

    public async Task<AddCampMemberOutcome> AddCampMemberToActiveSeasonAsync(
        Guid campId, Guid userId,
        CancellationToken cancellationToken = default, Guid? eventSettingsId = null)
    {
        var actorUserId = await _caller.RequireCampManagerAsync(campId, cancellationToken);
        if (userId == Guid.Empty)
            return AddCampMemberOutcome.InvalidUser;

        var openSeason = await FindOpenSeasonAsync(campId, eventSettingsId, cancellationToken);
        if (openSeason is null)
            return AddCampMemberOutcome.NoActiveSeason;

        var memberId = await EnsureActiveCampMemberAsync(openSeason.Id, userId, actorUserId, cancellationToken);
        return memberId is null ? AddCampMemberOutcome.InvalidUser : AddCampMemberOutcome.Added;
    }

    public async Task<AssignCampRoleOutcome> AddMemberWithRoleAsync(
        Guid campId, Guid roleDefinitionId, Guid userId,
        CancellationToken cancellationToken = default, Guid? eventSettingsId = null)
    {
        var actorUserId = await _caller.RequireCampManagerAsync(campId, cancellationToken);
        return await AddMemberWithRoleCoreAsync(campId, roleDefinitionId, userId, actorUserId, cancellationToken, eventSettingsId);
    }

    private async Task<AssignCampRoleOutcome> AddMemberWithRoleCoreAsync(
        Guid campId, Guid roleDefinitionId, Guid userId, Guid actorUserId,
        CancellationToken cancellationToken = default, Guid? eventSettingsId = null)
    {
        var openSeason = await FindOpenSeasonAsync(campId, eventSettingsId, cancellationToken);
        if (openSeason is null)
            return AssignCampRoleOutcome.SeasonNotFound;

        var user = await _userService.GetUserInfoAsync(userId, cancellationToken);
        if (user is null)
            return AssignCampRoleOutcome.MemberNotFound;
        return await _campRoleService.Value.AssignAsync(
            openSeason.Id, roleDefinitionId, Guid.Empty, actorUserId, cancellationToken, addUserId: userId);
    }

    public async Task<CampMembershipMutationResult> WithdrawCampMembershipRequestAsync(
        Guid campMemberId, CancellationToken cancellationToken = default)
    {
        var userId = _caller.RequireUserId();
        var member = await _repo.GetMemberForOwnMutationAsync(campMemberId, userId, cancellationToken);
        if (member is null) return CampMembershipMutationResult.Failure("Camps_Flash_RoleMemberNotFound");

        if (member.Status != CampMemberStatus.Pending)
            return CampMembershipMutationResult.Failure("Camps_Flash_WithdrawRequiresPending");

        await TransitionMemberToRemovedAsync(
            member, userId,
            CampsAuditActions.CampMemberWithdrawn,
            $"Withdrew camp membership request for season {member.CampSeason.Year}",
            cascadeRoleAssignments: true,
            cancellationToken);

        return CampMembershipMutationResult.Success();
    }

    public async Task<CampMembershipMutationResult> LeaveCampAsync(
        Guid campMemberId, CancellationToken cancellationToken = default)
    {
        var userId = _caller.RequireUserId();
        var member = await _repo.GetMemberForOwnMutationAsync(campMemberId, userId, cancellationToken);
        if (member is null)
        {
            return CampMembershipMutationResult.Failure("Camps_Flash_RoleMemberNotFound");
        }

        if (member.Status != CampMemberStatus.Active)
        {
            return CampMembershipMutationResult.Failure("Camps_Flash_LeaveRequiresActive");
        }

        await TransitionMemberToRemovedAsync(
            member, userId,
            CampsAuditActions.CampMemberLeft,
            $"Left camp season {member.CampSeason.Year}",
            cascadeRoleAssignments: true,
            cancellationToken);

        return CampMembershipMutationResult.Success();
    }

    public async Task<SetEarlyEntryOutcome> SetEarlyEntryAsync(
        Guid scopedCampId, Guid campMemberId, bool granted,
        CancellationToken cancellationToken = default)
    {
        var actorUserId = await _caller.RequireCampManagerAsync(scopedCampId, cancellationToken);
        var member = await _repo.GetMemberForCampMutationAsync(campMemberId, scopedCampId, cancellationToken);
        if (member is null) return SetEarlyEntryOutcome.MemberNotFound;

        if (member.HasEarlyEntry == granted)
            return SetEarlyEntryOutcome.NoChange;

        if (granted)
        {
            if (member.Status != CampMemberStatus.Active)
                return SetEarlyEntryOutcome.MemberNotActive;

            var current = await _repo.GetGrantedCountForSeasonAsync(member.CampSeasonId, cancellationToken);
            if (current >= member.CampSeason.EeSlotCount)
                return SetEarlyEntryOutcome.SlotCapExceeded;
        }
        else if (await HasEnteredEventAsync(member.UserId, member.CampSeason.EventSettingsId, cancellationToken))
        {
            // The grant is consumed once the holder is through the gate —
            // revoking it would free the slot for someone else, yielding
            // N+1 early entries from N slots.
            return SetEarlyEntryOutcome.MemberAlreadyEntered;
        }

        member.HasEarlyEntry = granted;
        await _repo.SaveMemberAsync(member, cancellationToken);

        await _auditLog.LogAsync(
            granted ? CampsAuditActions.CampEarlyEntryGranted : CampsAuditActions.CampEarlyEntryRevoked,
            nameof(CampMember), member.Id,
            granted
                ? $"Granted Early Entry to member in season {member.CampSeason.Year}."
                : $"Revoked Early Entry from member in season {member.CampSeason.Year}.",
            actorUserId,
            targetId: member.CampSeason.CampId, targetType: nameof(Camp));

        return SetEarlyEntryOutcome.Success;
    }

    /// <summary>An Attended participation row for the season's event (gate check-in via ticket sync).</summary>
    private async ValueTask<bool> HasEnteredEventAsync(Guid userId, Guid? eventSettingsId, CancellationToken ct) =>
        eventSettingsId is not null && (await _tickets.GetParticipationsAsync(userId, ct)).Any(p =>
            p.EventSettingsId == eventSettingsId && p.Status == ParticipationStatus.Attended);

    /// <summary>
    /// Special-role user-id lists (Lead/Workshop) keyed by season+role, plus the full
    /// named-role list per camp member — both projected from a single active-assignment
    /// fetch (active definitions, active members).
    /// </summary>
    internal sealed record CampRoleProjection(
        IReadOnlyDictionary<(Guid CampSeasonId, CampSpecialRole Role), IReadOnlyList<Guid>> SpecialRoleUserIds,
        IReadOnlyDictionary<Guid, IReadOnlyList<(string Name, int SortOrder)>> MemberRoles)
    {
        public static readonly CampRoleProjection Empty = new(
            new Dictionary<(Guid, CampSpecialRole), IReadOnlyList<Guid>>(),
            new Dictionary<Guid, IReadOnlyList<(string Name, int SortOrder)>>());
    }

    internal async Task<CampRoleProjection> GetRoleProjectionForYearsAsync(
        IReadOnlyCollection<int> years, CancellationToken cancellationToken)
    {
        if (years.Count == 0) return CampRoleProjection.Empty;

        var assignments = await _repo.GetActiveAssignmentsForYearsAsync(years, cancellationToken);

        var specialRoleUserIds = assignments
            .Where(a => a.Definition.SpecialRole is CampSpecialRole.Lead or CampSpecialRole.Workshop)
            .GroupBy(a => (a.CampSeasonId, a.Definition.SpecialRole))
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<Guid>)group
                    .Select(a => a.CampMember.UserId)
                    .Distinct()
                    .ToList());

        var memberRoles = assignments
            .GroupBy(a => a.CampMemberId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<(string Name, int SortOrder)>)group
                    .Select(a => (a.Definition.Name, a.Definition.SortOrder))
                    .ToList());

        return new CampRoleProjection(specialRoleUserIds, memberRoles);
    }

    internal static CampInfo CreateCampInfo(
        Camp camp,
        CampRoleProjection? roles = null)
    {
        return new CampInfo(
            camp.Id,
            camp.Slug,
            camp.ContactEmail,
            camp.ContactPhone,
            camp.IsSwissCamp,
            camp.TimesAtNowhere,
            camp.Seasons
                .Select(s => CreateCampSeasonInfo(s, includeEarlyEntryGrantCount: true, roles: roles))
                .ToList())
        {
            WebOrSocialUrl = camp.WebOrSocialUrl,
            Links = camp.Links,
            HideHistoricalNames = camp.HideHistoricalNames,
            HistoricalNames = camp.HistoricalNames
                .Select(name => name.Name)
                .ToList(),
            Images = camp.Images
                .Select(image => new CampImageSummary(image.Id, $"/{image.StoragePath}", image.SortOrder))
                .ToList()
        };
    }

    internal static CampSeasonInfo CreateCampSeasonInfo(
        CampSeason season,
        bool includeEarlyEntryGrantCount = false,
        CampRoleProjection? roles = null)
    {
        return new CampSeasonInfo(
            season.Id,
            season.CampId,
            season.Year,
            season.NameLockDate,
            season.Name,
            season.BlurbShort,
            season.Languages,
            season.Vibes.ToList(),
            season.Status,
            season.AcceptingMembers,
            season.KidsWelcome,
            season.AdultPlayspace,
            season.MemberCount,
            season.SoundZone,
            season.SpaceRequirement,
            season.ElectricalGrid,
            season.EeSlotCount,
            includeEarlyEntryGrantCount
                ? season.Members.Count(m => m.Status == CampMemberStatus.Active && m.HasEarlyEntry)
                : null,
            includeEarlyEntryGrantCount
                ? season.Members.Count(m => m.Status == CampMemberStatus.Active)
                : null)
        {
            EventSettingsId = season.EventSettingsId,
            BlurbLong = season.BlurbLong,
            KidsVisiting = season.KidsVisiting,
            KidsAreaDescription = season.KidsAreaDescription,
            HasPerformanceSpace = season.HasPerformanceSpace,
            PerformanceTypes = season.PerformanceTypes,
            Members = season.Members
                .Where(m => m.Status != CampMemberStatus.Removed)
                .Select(m => new CampSeasonMemberInfo(
                    m.Id,
                    m.UserId,
                    m.Status,
                    m.RequestedAt,
                    m.HasEarlyEntry)
                {
                    Roles = roles?.MemberRoles.GetValueOrDefault(m.Id, []) ?? []
                })
                .ToList(),
            LeadUserIds = roles?.SpecialRoleUserIds.GetValueOrDefault((season.Id, CampSpecialRole.Lead), []) ?? [],
            WorkshopLeadUserIds = roles?.SpecialRoleUserIds.GetValueOrDefault((season.Id, CampSpecialRole.Workshop), []) ?? []
        };
    }

    internal static CampEditData CreateCampEditData(Camp camp, CampSeason season, Guid? eventSettingsId, LocalDate today)
    {
        return new CampEditData(
            camp.Id,
            camp.Slug,
            season.Id,
            season.Year,
            eventSettingsId,
            season.NameLockDate.HasValue && today >= season.NameLockDate.Value,
            season.Name,
            camp.ContactEmail,
            camp.ContactPhone,
            camp.Links is { Count: > 0 }
                ? camp.Links.Select(l => l.Url).ToList()
                : camp.WebOrSocialUrl is not null
                    ? [camp.WebOrSocialUrl]
                    : [],
            camp.IsSwissCamp,
            camp.HideHistoricalNames,
            camp.TimesAtNowhere,
            season.BlurbLong,
            season.BlurbShort,
            season.Languages,
            season.AcceptingMembers,
            season.KidsWelcome,
            season.KidsVisiting,
            season.KidsAreaDescription,
            season.HasPerformanceSpace,
            season.PerformanceTypes,
            season.Vibes.ToList(),
            season.AdultPlayspace,
            season.MemberCount,
            season.SpaceRequirement,
            season.SoundZone,
            season.ElectricalGrid,
            camp.Images
                .Select(i => new CampImageSummary(i.Id, $"/{i.StoragePath}", i.SortOrder))
                .ToList(),
            camp.HistoricalNames
                .Select(h => new CampHistoricalNameSummary(h.Id, h.Name, h.Year, h.Source.ToString()))
                .ToList());
    }

    public async Task<CampInfo?> GetCampBySlugAsync(string slug, CancellationToken cancellationToken = default)
    {
        var camp = await _repo.GetBySlugAsync(slug, cancellationToken);
        if (camp is null) return null;
        var roles = await GetRoleProjectionForYearsAsync(
            camp.Seasons.Select(season => season.Year).Distinct().ToList(),
            cancellationToken);
        return CreateCampInfo(camp, roles: roles);
    }

    public async Task<CampInfo?> GetCampByIdAsync(Guid campId, CancellationToken cancellationToken = default)
    {
        var camp = await _repo.GetByIdAsync(campId, cancellationToken);
        if (camp is null) return null;
        var roles = await GetRoleProjectionForYearsAsync(
            camp.Seasons.Select(season => season.Year).Distinct().ToList(),
            cancellationToken);
        return CreateCampInfo(camp, roles: roles);
    }

    public async Task<CampEditData?> GetCampEditDataAsync(
        Guid campId,
        Guid? eventSettingsId = null,
        CancellationToken cancellationToken = default)
    {
        var camp = await _repo.GetByIdAsync(campId, cancellationToken);
        if (camp is null)
        {
            return null;
        }

        var targetEventId = eventSettingsId
            ?? (_settingsService.GetActiveEventSettings())?.Id;
        var season = camp.Seasons
            .FirstOrDefault(s => targetEventId is not null && s.EventSettingsId == targetEventId)
            ?? camp.Seasons
                .OrderByDescending(s => s.Year)
                .ThenByDescending(s => s.CreatedAt)
                .FirstOrDefault();

        if (season is null)
        {
            return null;
        }

        var grantedCount = await _repo.GetGrantedCountForSeasonAsync(season.Id, cancellationToken);
        return CreateCampEditData(
            camp,
            season,
            season.EventSettingsId,
            _clock.GetCurrentInstant().InUtc().Date) with
        {
            HasEarlyEntryCapacity = grantedCount < season.EeSlotCount
        };
    }

    public async Task<IReadOnlyList<CampInfo>> GetCampsForYearAsync(
        int year, CancellationToken cancellationToken = default)
    {
        var camps = await _repo.GetCampsWithLeadsForYearAsync(
            year, statusFilter: null, cancellationToken);
        var roles = await GetRoleProjectionForYearsAsync([year], cancellationToken);
        return camps.Select(c => CreateCampInfo(c, roles: roles)).ToList();
    }

    public async Task<CampSeasonInfo?> GetCampSeasonByIdAsync(
        Guid campSeasonId, CancellationToken cancellationToken = default)
    {
        var season = await _repo.GetSeasonByIdAsync(campSeasonId, cancellationToken);
        if (season is null) return null;
        var roles = await GetRoleProjectionForYearsAsync([season.Year], cancellationToken);
        return CreateCampSeasonInfo(
            season,
            roles: roles);
    }

    public async Task<CampMemberLookup?> GetCampMemberStatusAsync(Guid campMemberId, CancellationToken cancellationToken = default)
    {
        var row = await _repo.GetMemberLookupAsync(campMemberId, cancellationToken);
        return row is null ? null : new CampMemberLookup(row.Value.CampSeasonId, row.Value.UserId, row.Value.Status);
    }

    internal const int MaxHistoricalNameLength = 256;
    private const int MaxCampSlugLength = 256;

    public async Task<CampWriteResult<Camp>> CreateCampAsync(
        string name, string contactEmail, string contactPhone,
        string? webOrSocialUrl, List<CampLink>? links, bool isSwissCamp, int timesAtNowhere,
        CampSeasonData seasonData, List<string>? historicalNames, Guid eventSettingsId,
        CancellationToken cancellationToken = default)
    {
        var createdByUserId = _caller.RequireUserId();
        return await CreateCampCoreAsync(
            createdByUserId, name, contactEmail, contactPhone, webOrSocialUrl, links, isSwissCamp, timesAtNowhere,
            seasonData, historicalNames, eventSettingsId, cancellationToken);
    }

    private async Task<CampWriteResult<Camp>> CreateCampCoreAsync(
        Guid createdByUserId, string name, string contactEmail, string contactPhone,
        string? webOrSocialUrl, List<CampLink>? links, bool isSwissCamp, int timesAtNowhere,
        CampSeasonData seasonData, List<string>? historicalNames, Guid eventSettingsId,
        CancellationToken cancellationToken = default)
    {
        var targetEvent = (await GetRegistrationByEventAsync(cancellationToken))
            .FirstOrDefault(r => r.EventSettingsId == eventSettingsId);
        if (targetEvent is null)
            return new(null, "Camps_Flash_SeasonNotOpen");
        if (historicalNames?.Any(string.IsNullOrWhiteSpace) == true)
            return new(null, "Camps_Flash_NameRequired");
        if (historicalNames?.Any(n => n.Trim().Length > MaxHistoricalNameLength) == true)
            return new(null, "Camps_Validation_HistoricalNameLength");

        var slug = SlugHelper.GenerateSlug(name);
        if (slug.Length == 0)
            slug = "camp";
        if (SlugHelper.IsReservedCampSlug(slug))
        {
            return new(null, "Camps_Flash_ReservedName");
        }

        var baseSlug = slug;
        var suffix = 2;
        while (await _repo.SlugExistsAsync(slug, cancellationToken))
        {
            var suffixText = "-" + suffix.ToString(CultureInfo.InvariantCulture);
            var prefixLength = Math.Min(baseSlug.Length, MaxCampSlugLength - suffixText.Length);
            slug = baseSlug[..prefixLength].TrimEnd('-') + suffixText;
            suffix++;
        }

        var now = _clock.GetCurrentInstant();
        var camp = new Camp
        {
            Id = Guid.NewGuid(),
            Slug = slug,
            ContactEmail = contactEmail,
            ContactPhone = contactPhone,
            WebOrSocialUrl = links is { Count: > 0 } ? null : webOrSocialUrl,
            Links = links,
            IsSwissCamp = isSwissCamp,
            TimesAtNowhere = timesAtNowhere,
            CreatedByUserId = createdByUserId,
            CreatedAt = now,
            UpdatedAt = now
        };

        var season = CreateSeasonFromData(camp.Id, targetEvent.Year, name, seasonData, now);
        season.EventSettingsId = eventSettingsId;

        var member = new CampMember
        {
            Id = Guid.NewGuid(),
            CampSeasonId = season.Id,
            UserId = createdByUserId,
            Status = CampMemberStatus.Active,
            RequestedAt = now,
            ConfirmedAt = now,
            ConfirmedByUserId = createdByUserId,
        };

        var leadDef = await _repo.GetSpecialDefinitionAsync(CampSpecialRole.Lead, cancellationToken);
        CampRoleAssignment? leadAssignment = null;
        if (leadDef is not null)
        {
            leadAssignment = new CampRoleAssignment
            {
                Id = Guid.NewGuid(),
                CampSeasonId = season.Id,
                CampRoleDefinitionId = leadDef.Id,
                CampMemberId = member.Id,
                AssignedAt = now,
                AssignedByUserId = createdByUserId,
            };
        }
        else
        {
            _logger.LogWarning(
                "Camp Lead role definition missing while creating camp {CampId}; creator added as Active member without a lead assignment. Run 'Seed system roles'.",
                camp.Id);
        }

        List<CampHistoricalName>? historicalNameEntities = null;
        if (historicalNames is { Count: > 0 })
        {
            historicalNameEntities = historicalNames.Select(oldName => new CampHistoricalName
            {
                Id = Guid.NewGuid(),
                CampId = camp.Id,
                Name = oldName.Trim(),
                Source = CampNameSource.Manual,
                CreatedAt = now
            }).ToList();
        }

        await _repo.CreateCampAsync(camp, season, member, leadAssignment, historicalNameEntities, cancellationToken);

        await _auditLog.LogAsync(
            CampsAuditActions.CampCreated, nameof(Camp), camp.Id,
            $"Registered camp '{name}' for {targetEvent.EventName}",
            createdByUserId);

        await _systemTeamSync.SyncMembershipForUserAsync(
            createdByUserId, SystemTeamType.BarrioLeads, cancellationToken);

        return new(camp);
    }

    public async Task<CampWriteResult<CampSeason>> OptInToSeasonAsync(
        Guid campId, Guid eventSettingsId, CancellationToken cancellationToken = default)
    {
        var actorUserId = await _caller.RequireCampManagerAsync(campId, cancellationToken);
        return await OptInToSeasonCoreAsync(campId, eventSettingsId, actorUserId, cancellationToken);
    }

    private async Task<CampWriteResult<CampSeason>> OptInToSeasonCoreAsync(
        Guid campId, Guid eventSettingsId, Guid? actorUserId, CancellationToken cancellationToken = default)
    {
        var registration = await GetRegistrationByEventAsync(cancellationToken);
        var targetEvent = registration.FirstOrDefault(r => r.EventSettingsId == eventSettingsId);
        if (targetEvent is not { RegistrationOpen: true })
        {
            return new(null, "Camps_Flash_SeasonNotOpen");
        }

        if (await _repo.SeasonExistsAsync(
                campId, eventSettingsId, cancellationToken))
        {
            return new(null, "Camps_Flash_SeasonAlreadyExists");
        }

        var previousSeason = await _repo.GetLatestSeasonAsync(campId, cancellationToken);
        if (previousSeason is null) return new(null, "Camps_Flash_NoPreviousSeason");

        var hasApprovedSeason = await _repo.HasApprovedSeasonAsync(campId, cancellationToken);

        var now = _clock.GetCurrentInstant();
        var newSeason = hasApprovedSeason
            ? previousSeason.CreateApprovedRenewal(Guid.NewGuid(), targetEvent.Year, now)
            : previousSeason.CreatePendingRenewal(Guid.NewGuid(), targetEvent.Year, now);

        newSeason.EventSettingsId = eventSettingsId;
        await _repo.AddSeasonAsync(newSeason, cancellationToken);

        var description = $"Opted in to season {targetEvent.EventName} (auto-approved: {hasApprovedSeason})";
        if (actorUserId is { } actorId)
        {
            await _auditLog.LogAsync(
                CampsAuditActions.CampSeasonCreated, nameof(CampSeason), newSeason.Id,
                description, actorId,
                targetId: campId, targetType: nameof(Camp));
        }
        else
        {
            // Dev-persona provisioning runs before sign-in and has no human actor.
            await _auditLog.LogAsync(
                CampsAuditActions.CampSeasonCreated, nameof(CampSeason), newSeason.Id,
                description, nameof(CampService),
                targetId: campId, targetType: nameof(Camp));
        }

        return new(newSeason);
    }

    public async Task<CampUpdateResult> UpdateSeasonAsync(
        Guid scopedCampId, Guid seasonId, CampSeasonData data, CancellationToken cancellationToken = default)
    {
        var actorUserId = await _caller.RequireCampManagerAsync(scopedCampId, cancellationToken);
        string? refusalKey = null;
        var now = _clock.GetCurrentInstant();
        var year = 0;
        var campId = Guid.Empty;

        var found = await _repo.UpdateSeasonAsync(seasonId, season =>
        {
            if (season.CampId != scopedCampId)
            {
                refusalKey = "Camps_Flash_SeasonWrongCamp";
                return;
            }

            ApplySeasonDetails(season, data);
            season.UpdatedAt = now;

            year = season.Year;
            campId = season.CampId;
        }, cancellationToken);

        if (refusalKey is not null) return CampUpdateResult.Failure(refusalKey);
        if (!found)
        {
            return CampUpdateResult.Failure("Camps_Flash_RoleSeasonNotFound");
        }

        await _auditLog.LogAsync(
            CampsAuditActions.CampUpdated, nameof(CampSeason), seasonId,
            $"Updated season {year} details",
            actorUserId,
            targetId: campId, targetType: nameof(Camp));

        return CampUpdateResult.Success();
    }

    public async Task<CampAdminMutationResult> ApproveSeasonAsync(
        Guid seasonId, string? notes, CancellationToken cancellationToken = default)
    {
        var reviewedByUserId = await _caller.RequireCampsAdminAsync(cancellationToken);
        return await ApproveSeasonCoreAsync(seasonId, reviewedByUserId, notes, cancellationToken);
    }

    private async Task<CampAdminMutationResult> ApproveSeasonCoreAsync(
        Guid seasonId, Guid reviewedByUserId, string? notes, CancellationToken cancellationToken = default)
    {
        if (notes is { Length: > 2000 })
        {
            return new(false, "Review notes must be 2000 characters or fewer.");
        }

        string? refusal = null;
        var now = _clock.GetCurrentInstant();
        var year = 0;
        var campId = Guid.Empty;

        var found = await _repo.UpdateSeasonAsync(seasonId, season =>
        {
            if (season.Status != CampSeasonStatus.Pending)
            {
                refusal = $"Cannot approve a season with status {season.Status}.";
                return;
            }
            season.Approve(reviewedByUserId, notes, now);
            year = season.Year;
            campId = season.CampId;
        }, cancellationToken);

        if (refusal is not null) return new(false, refusal);
        if (!found) return new(false, "Season not found.");

        await _auditLog.LogAsync(
            CampsAuditActions.CampSeasonApproved, nameof(CampSeason), seasonId,
            $"Approved season {year}",
            reviewedByUserId,
            targetId: campId, targetType: nameof(Camp));
        return new(true);
    }

    public async Task<CampAdminMutationResult> RejectSeasonAsync(
        Guid seasonId, string notes, CancellationToken cancellationToken = default)
    {
        var reviewedByUserId = await _caller.RequireCampsAdminAsync(cancellationToken);
        if (notes is { Length: > 2000 })
        {
            return new(false, "Review notes must be 2000 characters or fewer.");
        }

        string? refusal = null;
        var now = _clock.GetCurrentInstant();
        var year = 0;
        var campId = Guid.Empty;

        var found = await _repo.UpdateSeasonAsync(seasonId, season =>
        {
            if (season.Status != CampSeasonStatus.Pending)
            {
                refusal = $"Cannot reject a season with status {season.Status}.";
                return;
            }
            season.Reject(reviewedByUserId, notes, now);
            year = season.Year;
            campId = season.CampId;
        }, cancellationToken);

        if (refusal is not null) return new(false, refusal);
        if (!found) return new(false, "Season not found.");

        await _auditLog.LogAsync(
            CampsAuditActions.CampSeasonRejected, nameof(CampSeason), seasonId,
            $"Rejected season {year}: {notes}",
            reviewedByUserId,
            targetId: campId, targetType: nameof(Camp));

        await NotifyPendingRequestersOfSeasonClosureAsync(seasonId, campId, year);
        return new(true);
    }

    public async Task<CampUpdateResult> WithdrawSeasonAsync(
        Guid scopedCampId, Guid seasonId, CancellationToken cancellationToken = default)
    {
        var actorUserId = await _caller.RequireCampManagerAsync(scopedCampId, cancellationToken);
        string? refusalKey = null;
        var now = _clock.GetCurrentInstant();
        var year = 0;
        var campId = Guid.Empty;

        var found = await _repo.UpdateSeasonAsync(seasonId, season =>
        {
            if (season.CampId != scopedCampId)
            {
                refusalKey = "Camps_Flash_SeasonWrongCamp";
                return;
            }

            if (season.Status is not (CampSeasonStatus.Pending or CampSeasonStatus.Active))
            {
                refusalKey = "Camps_Flash_SeasonWithdrawRequiresOpen";
                return;
            }
            season.Withdraw(now);
            year = season.Year;
            campId = season.CampId;
        }, cancellationToken);

        if (refusalKey is not null) return CampUpdateResult.Failure(refusalKey);
        if (!found)
        {
            return CampUpdateResult.Failure("Camps_Flash_RoleSeasonNotFound");
        }

        await _auditLog.LogAsync(
            CampsAuditActions.CampSeasonWithdrawn, nameof(CampSeason), seasonId,
            $"Withdrew from season {year}",
            actorUserId,
            targetId: campId, targetType: nameof(Camp));

        await NotifyPendingRequestersOfSeasonClosureAsync(seasonId, campId, year);

        return CampUpdateResult.Success();
    }

    public async Task<CampUpdateResult> MarkSeasonFullAsync(
        Guid scopedCampId, Guid seasonId, CancellationToken cancellationToken = default)
    {
        var actorUserId = await _caller.RequireCampManagerAsync(scopedCampId, cancellationToken);
        string? refusalKey = null;
        var now = _clock.GetCurrentInstant();
        var year = 0;

        var found = await _repo.UpdateSeasonAsync(seasonId, season =>
        {
            if (season.CampId != scopedCampId)
            {
                refusalKey = "Camps_Flash_SeasonWrongCamp";
                return;
            }

            if (season.Status != CampSeasonStatus.Active)
            {
                refusalKey = "Camps_Flash_SeasonFullRequiresActive";
                return;
            }

            season.MarkFull(now);
            year = season.Year;
        }, cancellationToken);

        if (refusalKey is not null) return CampUpdateResult.Failure(refusalKey);
        if (!found)
        {
            return CampUpdateResult.Failure("Camps_Flash_RoleSeasonNotFound");
        }

        await _auditLog.LogAsync(
            CampsAuditActions.CampSeasonStatusChanged, nameof(CampSeason), seasonId,
            $"Season {year} status set to Full",
            actorUserId,
            targetId: scopedCampId, targetType: nameof(Camp));

        return CampUpdateResult.Success();
    }

    public async Task<CampAdminMutationResult> ReactivateSeasonAsync(Guid seasonId, CancellationToken cancellationToken = default)
    {
        var actorUserId = await _caller.RequireCampsAdminAsync(cancellationToken);
        string? refusal = null;
        var now = _clock.GetCurrentInstant();
        var year = 0;
        var campId = Guid.Empty;
        var previousStatus = CampSeasonStatus.Pending;
        var newStatus = CampSeasonStatus.Pending;

        var found = await _repo.UpdateSeasonAsync(seasonId, season =>
        {
            if (season.Status is not (CampSeasonStatus.Full or CampSeasonStatus.Withdrawn))
            {
                refusal = $"Cannot reactivate a season with status {season.Status}.";
                return;
            }
            previousStatus = season.Status;
            newStatus = season.Reactivate(now);
            year = season.Year;
            campId = season.CampId;
        }, cancellationToken);

        if (refusal is not null) return new(false, refusal);
        if (!found) return new(false, "Season not found.");

        await _auditLog.LogAsync(
            CampsAuditActions.CampSeasonStatusChanged, nameof(CampSeason), seasonId,
            $"Season {year} status changed from {previousStatus} to {newStatus}",
            actorUserId,
            targetId: campId, targetType: nameof(Camp));
        return new(true);
    }

    public async Task<IReadOnlyList<CampEventRegistration>> GetRegistrationByEventAsync(
        CancellationToken cancellationToken = default)
    {
        var rows = (await _repo.GetEventSettingsAsync(cancellationToken)).ToDictionary(r => r.EventSettingsId);
        return [.. (await _settingsService.GetAllEventSettingsAsync(cancellationToken))
            .Where(e => e.Status != EventSettingsStatus.Deleted)
            .Select(e =>
            {
                var row = rows.GetValueOrDefault(e.Id);
                return new CampEventRegistration(e.Id, e.EventName, e.Year, row?.RegistrationOpen == true)
                {
                    GateOpeningDate = e.GateOpeningDate,
                    RegistrationInfo = row?.RegistrationInfo,
                };
            })];
    }

    public async Task OpenSeasonAsync(Guid eventSettingsId, CancellationToken cancellationToken = default) =>
        await SetRegistrationOpenAsync(eventSettingsId, open: true, await _caller.RequireCampsAdminAsync(cancellationToken), cancellationToken);

    public async Task CloseSeasonAsync(Guid eventSettingsId, CancellationToken cancellationToken = default) =>
        await SetRegistrationOpenAsync(eventSettingsId, open: false, await _caller.RequireCampsAdminAsync(cancellationToken), cancellationToken);

    public async Task SetRegistrationInfoAsync(
        Guid eventSettingsId, string? registrationInfo, CancellationToken cancellationToken = default)
    {
        var actorUserId = await _caller.RequireCampsAdminAsync(cancellationToken);
        var target = (await GetRegistrationByEventAsync(cancellationToken))
            .FirstOrDefault(r => r.EventSettingsId == eventSettingsId)
            ?? throw new InvalidOperationException($"Event {eventSettingsId} not found.");
        // Empty, not null: a cleared event must not fall back to City Planning's old copy.
        var trimmed = registrationInfo?.Trim() ?? string.Empty;
        // Complete the save and audit together even if the caller stops waiting.
        if (await _repo.SetRegistrationInfoAsync(eventSettingsId, trimmed, CancellationToken.None))
        {
            await _auditLog.LogAsync(
                CampsAuditActions.CampRegistrationInfoUpdated, nameof(CampEventSettings), eventSettingsId,
                trimmed.Length == 0
                    ? $"Cleared the registration info for {target.EventName}"
                    : $"Updated the registration info for {target.EventName}",
                actorUserId);
        }
    }

    private async Task SetRegistrationOpenAsync(
        Guid eventSettingsId, bool open, Guid actorUserId, CancellationToken cancellationToken)
    {
        var target = (await GetRegistrationByEventAsync(cancellationToken))
            .FirstOrDefault(r => r.EventSettingsId == eventSettingsId)
            ?? throw new InvalidOperationException($"Event {eventSettingsId} not found.");
        // Complete the save and audit together even if the caller stops waiting.
        var changed = await _repo.SetRegistrationOpenAsync(eventSettingsId, open, CancellationToken.None);
        if (changed && target.RegistrationOpen != open)
        {
            await _auditLog.LogAsync(
                open ? CampsAuditActions.CampRegistrationOpened : CampsAuditActions.CampRegistrationClosed,
                nameof(CampEventSettings), eventSettingsId,
                $"{(open ? "Opened" : "Closed")} camp registration for {target.EventName}", actorUserId);
        }
    }

    public async Task SetNameLockDateAsync(
        Guid eventSettingsId, LocalDate lockDate, CancellationToken cancellationToken = default)
    {
        var actorUserId = await _caller.RequireCampsAdminAsync(cancellationToken);
        var settings = await _repo.GetSettingsReadOnlyAsync(cancellationToken)
            ?? throw new InvalidOperationException("Camp settings not found.");
        var registration = await GetRegistrationByEventAsync(cancellationToken);
        var targetEvent = registration.FirstOrDefault(r => r.EventSettingsId == eventSettingsId)
            ?? throw new InvalidOperationException($"Event {eventSettingsId} not found.");
        // Complete the save and audit together even if the caller stops waiting.
        var changed = await _repo.SetNameLockDateForEventAsync(
            eventSettingsId, lockDate, CancellationToken.None);
        if (changed > 0)
        {
            await _auditLog.LogAsync(CampsAuditActions.CampNameLockDateChanged, nameof(CampSettings), settings.Id,
                $"Set name lock date for {targetEvent.EventName} to {lockDate.ToInvariantDate()} on {changed} camp seasons", actorUserId);
        }
    }

    public async Task<CampUpdateResult> ChangeSeasonNameAsync(
        Guid scopedCampId, Guid seasonId, string newName, Guid actorUserId, CancellationToken cancellationToken = default)
    {
        string? refusalKey = null;
        var now = _clock.GetCurrentInstant();
        var today = now.InUtc().Date;

        string? oldName = null;
        var campId = Guid.Empty;

        var found = await _repo.ApplyNameChangeAsync(seasonId, season =>
        {
            if (season.CampId != scopedCampId)
            {
                refusalKey = "Camps_Flash_SeasonWrongCamp";
                return null;
            }

            if (season.NameLockDate.HasValue && today >= season.NameLockDate.Value)
            {
                refusalKey = "Camps_Edit_NameLocked";
                return null;
            }

            if (string.Equals(season.Name, newName, StringComparison.Ordinal))
            {
                return null;
            }

            oldName = season.Name;
            campId = season.CampId;

            var historyEntry = new CampHistoricalName
            {
                Id = Guid.NewGuid(),
                CampId = season.CampId,
                Name = season.Name,
                Year = season.Year,
                Source = CampNameSource.NameChange,
                CreatedAt = now
            };

            season.Name = newName;
            season.UpdatedAt = now;

            return historyEntry;
        }, cancellationToken);

        if (refusalKey is not null) return CampUpdateResult.Failure(refusalKey);
        if (!found)
        {
            return CampUpdateResult.Failure("Camps_Flash_RoleSeasonNotFound");
        }

        if (oldName is null)
        {
            return CampUpdateResult.Success();
        }

        await _auditLog.LogAsync(
            CampsAuditActions.CampNameChanged, nameof(CampSeason), seasonId,
            $"Name changed from '{oldName}' to '{newName}'",
            actorUserId,
            targetId: campId, targetType: nameof(Camp));

        return CampUpdateResult.Success();
    }

    internal static CampSeason CreateSeasonFromData(
        Guid campId, int year, string name, CampSeasonData data, Instant now)
    {
        var season = new CampSeason
        {
            Id = Guid.NewGuid(),
            CampId = campId,
            Year = year,
            Name = name,
            Status = CampSeasonStatus.Pending,
            CreatedAt = now,
            UpdatedAt = now
        };
        ApplySeasonDetails(season, data);
        return season;
    }

    private static void ApplySeasonDetails(CampSeason season, CampSeasonData data)
    {
        season.BlurbLong = data.BlurbLong;
        season.BlurbShort = data.BlurbShort;
        season.Languages = data.Languages;
        season.AcceptingMembers = data.AcceptingMembers;
        season.KidsWelcome = data.KidsWelcome;
        season.KidsVisiting = data.KidsVisiting;
        season.KidsAreaDescription = data.KidsAreaDescription;
        season.HasPerformanceSpace = data.HasPerformanceSpace;
        season.PerformanceTypes = data.PerformanceTypes;
        season.Vibes = [.. data.Vibes];
        season.AdultPlayspace = data.AdultPlayspace;
        season.MemberCount = data.MemberCount;
        season.SpaceRequirement = data.SpaceRequirement;
        season.SoundZone = data.SoundZone;
        season.ElectricalGrid = data.ElectricalGrid;
    }

    public async Task<CampAdminMutationResult> SetCampSeasonEeSlotCountAsync(
        Guid campSeasonId, int slotCount,
        CancellationToken cancellationToken = default)
    {
        var actorUserId = await _caller.RequireCampsAdminAsync(cancellationToken);
        if (slotCount < 0)
            return new(false, "EE slot count cannot be negative.");

        var result = await _repo.SetCampSeasonEeSlotCountAsync(campSeasonId, slotCount, cancellationToken);
        if (result is null)
            return new(false, "Camp season not found.");

        var (oldValue, newValue, campId) = result.Value;
        if (oldValue == newValue) return new(true);

        await _auditLog.LogAsync(
            CampsAuditActions.CampSeasonEeSlotCountChanged,
            nameof(CampSeason), campSeasonId,
            $"EE slot count changed from {oldValue} to {newValue}.",
            actorUserId,
            targetId: campId, targetType: nameof(Camp));
        return new(true);
    }

    public async Task<CampAdminMutationResult> DeleteCampAsync(Guid campId, CancellationToken cancellationToken = default)
    {
        var actorUserId = await _caller.RequireAdminAsync(cancellationToken);
        var camp = await _repo.GetByIdAsync(campId, cancellationToken);
        if (camp is null) return new(false, "Camp not found.");

        // Other sections key rows on CampSeasonId; listeners clear them before the delete, inside one ambient
        // transaction so a failure in either can't leave a live camp with its dependent rows gone. A listener write
        // landing between cleanup and commit still orphans a row: an accepted trade.
        var seasonIds = camp.Seasons.Select(s => s.Id).ToList();
        IReadOnlyList<string>? deletedImagePaths = null;
        var attempted = false;
        try
        {
            using (var scope = new TransactionScope(
                TransactionScopeOption.Required,
                new TransactionOptions { IsolationLevel = IsolationLevel.ReadCommitted },
                TransactionScopeAsyncFlowOption.Enabled))
            {
                if (seasonIds.Count > 0)
                {
                    var removed = 0;
                    foreach (var listener in _deletionListeners.Value)
                        removed += await listener.CampSeasonsDeletingAsync(seasonIds, cancellationToken);
                    if (removed > 0)
                    {
                        _logger.LogInformation(
                            "Deleted {Rows} dependent rows for {Seasons} seasons of camp {CampId}",
                            removed, seasonIds.Count, campId);
                    }
                }

                attempted = true;
                deletedImagePaths = await _repo.DeleteCampAsync(campId, cancellationToken);
                if (deletedImagePaths is null)
                {
                    return new(false, "Camp not found.");
                }

                scope.Complete();
            }

            await _auditLog.LogAsync(
                CampsAuditActions.CampDeleted, nameof(Camp), campId,
                $"Camp {campId} permanently deleted",
                actorUserId);

            return new(true);
        }
        finally
        {
            if (attempted)
            {
                var deleted = false;
                try
                {
                    // Verify after the transaction scope exits; a failed save may have committed or rolled back.
                    deleted = await _repo.GetByIdAsync(campId, CancellationToken.None) is null;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Could not verify camp {CampId} deletion before image cleanup", campId);
                }

                if (deleted)
                {
                    foreach (var path in deletedImagePaths ?? camp.Images.Select(image => image.StoragePath).ToList())
                    {
                        try
                        {
                            await _fileStorage.DeleteAsync(path, CancellationToken.None);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex,
                                "Failed to delete camp image file at {StoragePath} during camp delete for {CampId}; DB row already removed",
                                path, campId);
                        }
                    }
                }
            }
        }
    }

    private static readonly ResourceManager NoticeResources = new(typeof(CampsResource));

    public async Task NotifyPendingRequestersOfSeasonClosureAsync(
        Guid seasonId, Guid campId, int year)
    {
        // The season change is committed; finish its notifications independently of the request.
        try
        {
            var pendingUserIds = await _repo.GetPendingRequesterIdsAsync(seasonId, CancellationToken.None);
            if (pendingUserIds.Count == 0) return;

            var camp = await _repo.GetByIdAsync(campId, CancellationToken.None);
            var name = camp?.Seasons.FirstOrDefault(s => s.Id == seasonId)?.Name ?? camp?.Slug;
            var recipientsByCulture = new Dictionary<CultureInfo, List<Guid>>();
            var recipientIds = new HashSet<Guid>();
            foreach (var userId in pendingUserIds)
            {
                var (recipientId, culture) = await ResolveRecipientAsync(userId);
                if (!recipientIds.Add(recipientId)) continue;
                if (!recipientsByCulture.TryGetValue(culture, out var recipients))
                {
                    recipients = [];
                    recipientsByCulture.Add(culture, recipients);
                }
                recipients.Add(recipientId);
            }
            foreach (var (culture, recipients) in recipientsByCulture)
            {
                try
                {
                    var campName = name ?? NoticeResources.GetString("Camps_Notification_GenericCamp", culture)!;
                    var title = string.Format(culture, NoticeResources.GetString("Camps_Notification_SeasonClosed", culture)!, year, campName);
                    await _notificationEmitter.SendAsync(
                        CampsNotificationSources.CampMembershipSeasonClosed,
                        NotificationClass.Informational,
                        NotificationPriority.Normal,
                        title,
                        recipients,
                        body: NoticeResources.GetString("Camps_Notification_SeasonClosedBody", culture),
                        cancellationToken: CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to send CampMembershipSeasonClosed notification for season {SeasonId} in {Culture}", seasonId, culture.Name);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to prepare CampMembershipSeasonClosed notifications for season {SeasonId}", seasonId);
        }
    }

    public async Task NotifyDecisionAsync(Guid campId, Guid seasonId, Guid userId, Guid memberId, bool approved)
    {
        // Membership is committed; request cancellation must not skip its notification.
        try
        {
            var camp = await _repo.GetByIdAsync(campId, CancellationToken.None);
            var slug = approved ? camp?.Slug : null;
            var season = camp?.Seasons.FirstOrDefault(s => s.Id == seasonId);
            var actionUrl = slug is null ? null : season?.EventSettingsId is { } eventId
                ? $"/Barrios/{slug}/Season/{eventId}"
                : $"/Barrios/{slug}";
            var (recipientId, culture) = await ResolveRecipientAsync(userId);
            var campName = season?.Name ?? camp?.Slug
                ?? NoticeResources.GetString("Camps_Notification_GenericCamp", culture)!;
            var titleKey = approved ? "Camps_Notification_MembershipApproved" : "Camps_Notification_MembershipRejected";
            var title = string.Format(culture, NoticeResources.GetString(titleKey, culture)!, campName);
            await _notificationEmitter.SendAsync(
                approved ? CampsNotificationSources.CampMembershipApproved : CampsNotificationSources.CampMembershipRejected,
                NotificationClass.Informational,
                NotificationPriority.Normal,
                title,
                [recipientId],
                body: null,
                actionUrl: actionUrl,
                actionLabel: slug is null ? null : NoticeResources.GetString("Camps_Notification_ViewCamp", culture),
                cancellationToken: CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to notify requester {UserId} about {Decision} camp membership {MemberId}",
                userId, approved ? "approved" : "rejected", memberId);
        }
    }

    private async Task<(Guid UserId, CultureInfo Culture)> ResolveRecipientAsync(Guid userId)
    {
        try
        {
            var person = await _userService.GetUserInfoAsync(userId, CancellationToken.None);
            var language = person?.PreferredLanguage;
            return (person?.Id ?? userId, CultureInfo.GetCultureInfo(language.IsSupportedCultureCode() ? language! : "en"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to resolve notification language for user {UserId}; using English", userId);
            return (userId, CultureInfo.GetCultureInfo("en"));
        }
    }
}
