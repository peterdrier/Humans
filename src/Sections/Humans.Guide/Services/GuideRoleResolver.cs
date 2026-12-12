using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Camps.Contracts;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;

namespace Humans.Guide.Services;

internal sealed class GuideRoleResolver(
    ITeamService teamService,
    ICampLeadDirectory campLeadDirectory,
    IUserService users,
    ICurrentUserContext caller,
    ISystemRoleService roles,
    GuideRolePrivilegeMap privilegeMap) : IGuideRoleResolver
{
    public async Task<GuideRoleContext> ResolveAsync(CancellationToken cancellationToken = default)
    {
        if (caller.UserId is not { } userId
            || await users.GetUserInfoAsync(userId, cancellationToken) is not { } viewer)
        {
            return GuideRoleContext.Anonymous;
        }

        var systemRoles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var role in privilegeMap.MappedRoles)
        {
            if (await roles.HasActiveRoleAsync(viewer.Id, role, cancellationToken))
                systemRoles.Add(role);
        }

        // Camp lead is a per-camp role, not a system role: the guide's unit of visibility is
        // "leads some camp this year", the same way IsTeamCoordinator is "coordinates
        // some team".
        var isCampLead = await campLeadDirectory.IsLeadAnywhereAsync(viewer.Id, cancellationToken);

        // TeamInfo.Members holds only active memberships.
        var teamsById = await teamService.GetTeamsAsync(cancellationToken);
        var isCoordinator = teamsById.Values.Any(t =>
            t.Members.Any(m => m.UserId == viewer.Id && m.Role == TeamMemberRole.Coordinator));

        return new GuideRoleContext(
            IsTeamCoordinator: isCoordinator,
            IsCampLead: isCampLead,
            SystemRoles: systemRoles);
    }
}
