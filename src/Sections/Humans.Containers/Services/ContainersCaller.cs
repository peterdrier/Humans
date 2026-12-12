using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Camps.Contracts;
using Humans.CityPlanning.Contracts;
using Humans.Containers.Contracts;
using Humans.Settings.Contracts;
using Humans.Users.Contracts;

namespace Humans.Containers.Services;

/// <summary>
/// Who may manage or place a camp's containers: Camps Admin (or Admin) and the city-planning team always; the camp's
/// lead for the event, and for placing only while container placement is open.
/// </summary>
internal sealed class ContainersCaller(
    ICurrentUserContext caller,
    IUserService users,
    ISystemRoleService roles,
    ICampService camps,
    ICityPlanningService cityPlanning,
    ISettingsService settings)
{
    public async Task<bool> CanAsync(
        Guid? campId, Guid? eventSettingsId, ContainerOperation operation, CancellationToken ct = default) =>
        await GetUserIdAsync(ct) is { } userId && await AllowsAsync(userId, campId, eventSettingsId, operation, ct);

    public async Task<Guid> RequireAsync(
        Guid? campId, Guid? eventSettingsId, ContainerOperation operation, CancellationToken ct = default)
    {
        var userId = await GetUserIdAsync(ct) ?? throw new AccessDeniedException("Only a signed-in member does this.");
        if (!await AllowsAsync(userId, campId, eventSettingsId, operation, ct))
            throw new AccessDeniedException("Only Camps Admin, the city-planning team or the camp's lead does this.");
        return userId;
    }

    /// <summary>The camps the caller leads in the event.</summary>
    public async Task<IReadOnlySet<Guid>> GetLeadCampIdsAsync(Guid eventSettingsId, CancellationToken ct = default) =>
        await GetUserIdAsync(ct) is { } userId
            ? (await camps.GetCampsForEventAsync(eventSettingsId, ct))
                .Where(camp => LeadsFor(camp, userId, eventSettingsId)).Select(camp => camp.Id).ToHashSet()
            : new HashSet<Guid>();

    /// <summary>Camps Admin, Admin or the city-planning team: every camp's containers.</summary>
    public async Task<bool> SeesEveryCampAsync(CancellationToken ct = default) =>
        await GetUserIdAsync(ct) is { } userId && await SeesEveryCampAsync(userId, ct);

    private async Task<bool> AllowsAsync(
        Guid userId, Guid? campId, Guid? eventSettingsId, ContainerOperation operation, CancellationToken ct)
    {
        if (await SeesEveryCampAsync(userId, ct)) return true;
        if (campId is null) return false;

        // No event and no active event: nothing to authorize.
        if ((eventSettingsId ?? settings.GetActiveEventSettings()?.Id) is not { } eventId) return false;

        var camp = (await camps.GetCampsForEventAsync(eventId, ct)).FirstOrDefault(c => c.Id == campId);
        if (camp is null || !LeadsFor(camp, userId, eventId)) return false;

        return operation != ContainerOperation.Place || await cityPlanning.IsContainerPlacementOpenAsync(eventId, ct);
    }

    private async Task<bool> SeesEveryCampAsync(Guid userId, CancellationToken ct) =>
        await roles.IsUserAdminAsync(userId, ct)
        || await roles.HasActiveRoleAsync(userId, CampsRoles.CampsAdmin, ct)
        || await cityPlanning.IsCityPlanningTeamMemberAsync(userId, ct);

    private static bool LeadsFor(CampInfo camp, Guid userId, Guid eventSettingsId) =>
        camp.Seasons.Any(s => s.EventSettingsId == eventSettingsId && s.IsLead(userId));

    /// <summary>The caller's account, the survivor for a merged-away cookie; null for nobody and system callers.</summary>
    private async Task<Guid?> GetUserIdAsync(CancellationToken ct) =>
        caller.UserId is { } id ? (await users.GetUserInfoAsync(id, ct))?.Id : null;
}
