using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Permissions.Contracts;
using Humans.Teams.Contracts;
using NSubstitute;

namespace Humans.Teams.Tests.Infrastructure;

/// <summary>
/// Stands in for Permissions with today's Teams rule, so service tests keep setting up coordinators and admins: the
/// system, Admin, Teams Admin, or a coordinator of the team or its department holds every Teams permission.
/// </summary>
internal static class TestTeamPermissions
{
    public static IPermissionService Create(ISystemRoleService roles, Func<ITeamService> teams, ICurrentUserContext caller)
    {
        async Task<bool> HoldsAsync(Owner owner)
        {
            if (caller.SystemName is not null)
                return true;
            if (caller.UserId is not { } userId)
                return false;
            return await roles.IsUserAdminAsync(userId)
                || await roles.IsUserTeamsAdminAsync(userId)
                || await teams().IsUserCoordinatorOfTeamAsync(owner.Id, userId);
        }

        var permissions = Substitute.For<IPermissionService>();
        permissions.HasAsync(Arg.Any<string>(), Arg.Any<Owner>(), Arg.Any<CancellationToken>())
            .Returns(call => HoldsAsync(call.ArgAt<Owner>(1)));
        permissions.RequireAsync(Arg.Any<string>(), Arg.Any<Owner>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                if (!await HoldsAsync(call.ArgAt<Owner>(1)))
                    throw new AccessDeniedException();
            });
        return permissions;
    }
}
