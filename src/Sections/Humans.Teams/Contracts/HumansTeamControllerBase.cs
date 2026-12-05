using Humans.Teams.Services;
using Humans.Base.Enums;
using Humans.Base.Controllers;
using Humans.Teams.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Humans.Users.Contracts;

namespace Humans.Teams.Contracts;

/// <summary>
/// Also used by Shifts' <c>ShiftAdminController</c>. Under <c>Contracts/</c>, not the leaf, because it derives from
/// <c>HumansControllerBase</c>, which no <c>.Contracts</c> leaf may reference.
/// </summary>
public abstract class HumansTeamControllerBase(
    IUserService userService,
    ITeamService teamService,
    IAuthorizationService authorizationService) : HumansControllerBase(userService)
{
    protected IAuthorizationService AuthorizationService => authorizationService;

    protected async Task<(IActionResult? ErrorResult, Guid UserId, TeamInfo Team)> ResolveTeamManagementAsync(string slug)
    {
        return await ResolveTeamAccessAsync(
            slug,
            static _ => true,
            async (team, _) =>
            {
                var result = await authorizationService.AuthorizeAsync(
                    User, TeamOwner.Of(team.Id), TeamPermissionRequirements.Manage);
                return result.Succeeded;
            });
    }

    /// <summary>The team's managers, or a Teams reader (Board) who sees the page with <c>CanManage</c> false.</summary>
    protected async Task<(IActionResult? ErrorResult, Guid UserId, TeamInfo Team, bool CanManage)> ResolveTeamViewAsync(
        string slug)
    {
        var canManage = false;
        var (error, userId, team) = await ResolveTeamAccessAsync(
            slug,
            static _ => true,
            async (team, _) =>
            {
                canManage = (await authorizationService.AuthorizeAsync(
                    User, TeamOwner.Of(team.Id), TeamPermissionRequirements.Manage)).Succeeded;
                return canManage || (await authorizationService.AuthorizeAsync(User, TeamsPolicies.Read)).Succeeded;
            });
        return (error, userId, team, canManage);
    }

    protected async Task<(IActionResult? ErrorResult, Guid UserId, TeamInfo Team)> ResolveEarlyEntryManagementAsync(string slug)
    {
        return await ResolveTeamAccessAsync(
            slug,
            static _ => true,
            async (team, _) =>
            {
                var result = await authorizationService.AuthorizeAsync(
                    User, TeamOwner.Of(team.Id), TeamPermissionRequirements.EarlyEntry);
                return result.Succeeded;
            });
    }

    protected Task<(IActionResult? ErrorResult, Guid UserId, TeamInfo Team)> ResolveDepartmentAccessAsync(
        string slug,
        Func<TeamInfo, Guid, Task<bool>> canAccessAsync)
    {
        return ResolveTeamAccessAsync(
            slug,
            static team => team.SystemTeamType == SystemTeamType.None,
            canAccessAsync);
    }

    private async Task<(IActionResult? ErrorResult, Guid UserId, TeamInfo Team)> ResolveTeamAccessAsync(
        string slug,
        Func<TeamInfo, bool> teamFilter,
        Func<TeamInfo, Guid, Task<bool>> canAccessAsync)
    {
        if (GetCurrentUserId() is not { } userId)
        {
            return (NotFound(), default, null!);
        }

        var team = TeamSlugResolver.Find(await teamService.GetTeamsAsync(), slug);
        if (team is null || !teamFilter(team))
        {
            return (NotFound(), userId, null!);
        }

        if (!await canAccessAsync(team, userId))
        {
            return (Forbid(), userId, team);
        }

        return (null, userId, team);
    }
}
