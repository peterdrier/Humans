using System.ComponentModel;
using Humans.Base.Extensions;
using Humans.Base.Authorization;
using Humans.Permissions.Contracts;
using Humans.Teams.Contracts;
using Humans.Teams.Services;
using Humans.Users.Contracts;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Humans.Teams.Mcp;

[McpServerToolType]
[Authorize]
internal sealed class TeamsTool(ITeamManagementService teams, ITeamPageService pages, IPermissionService permissions, IUserService users)
{
    [McpServerTool(Name = "teams", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Team directory or page, with children and management access.")]
    public async Task<object> ReadAsync(
        RequestContext<CallToolRequestParams> context,
        [Description("Slug or id for details.")] string? team = null,
        [Description("Only managed teams, including sub-teams.")] bool managed = false,
        CancellationToken ct = default)
    {
        var actor = context.User?.GetUserId() ?? throw new McpException("Sign in first.");
        var viewer = await users.GetUserInfoAsync(actor, ct) is { HasProfile: true } ? actor : (Guid?)null;
        IReadOnlyList<Owner> owners = viewer is null ? [] : await permissions.GetOwnersAsync(actor, TeamsPermissions.Manage, ct);
        var managedIds = owners.Where(o => string.Equals(o.Kind, TeamOwner.Kind, StringComparison.Ordinal)).Select(o => o.Id).ToHashSet();
        if (team is not null)
        {
            var found = Guid.TryParse(team, out var id) ? await teams.GetTeamAsync(id, ct) : await teams.GetTeamBySlugAsync(team, ct);
            var page = found is null ? null : await pages.GetTeamPageDetailAsync(found.Slug, viewer, ct);
            if (page is null || (managed && !managedIds.Contains(page.Team.Id))) throw new McpException("No such team.");
            var people = await users.GetUserInfosAsync(page.Members.Select(m => m.UserId), ct);
            return new TeamView(page.Team.Id, page.Team.DisplayName, page.Team.Slug, page.Team.Description,
                page.Team.PageContent, page.Team.IsActive, page.Team.RequiresApproval, page.Team.ParentTeam?.Slug,
                page.CanCurrentUserManage, page.Team.CallsToAction.Select(Link).ToList(),
                page.ChildTeams.Select(t => new TeamLink(t.Id, t.Name, t.Slug)).ToList(),
                page.Members.Select(m => new TeamPerson(m.UserId, people.GetValueOrDefault(m.UserId)?.BurnerName, m.Role.ToString())).ToList(),
                page.Resources.Select(r => new TeamResource(r.Name, r.Url)).ToList());
        }

        if (managed)
        {
            var rows = new List<TeamRow>();
            foreach (var item in (await teams.GetTeamsAsync(ct)).Values.Where(t => t.IsActive && managedIds.Contains(t.Id)))
            {
                var page = await pages.GetTeamPageDetailAsync(item.Slug, viewer, ct);
                if (page is not null)
                    rows.Add(new(item.Id, item.Name, item.Slug, item.Description, page.Team.ParentTeam?.Slug, page.Members.Count, true));
            }
            return rows.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        var directory = await pages.GetTeamDirectoryAsync(viewer, ct);
        return directory.MyTeams.Concat(directory.Departments).Concat(directory.SystemTeams).Concat(directory.HiddenTeams)
            .Select(t => new TeamRow(t.Id, t.Name, t.Slug, t.Description, t.ParentTeamSlug, t.MemberCount, managedIds.Contains(t.Id)))
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static TeamCallToAction Link(CallToAction link) => new(link.Text, link.Url, link.Style);
}

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record TeamRow(Guid Id, string Name, string Slug, string? Description, string? Parent, int Members, bool Manage);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record TeamView(Guid Id, string Name, string Slug, string? Description, string? Content, bool Active,
    bool RequiresApproval, string? Parent, bool Manage, IReadOnlyList<TeamCallToAction> Links,
    IReadOnlyList<TeamLink> Children, IReadOnlyList<TeamPerson> Members, IReadOnlyList<TeamResource> Resources);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record TeamLink(Guid Id, string Name, string Slug);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record TeamPerson(Guid Id, string? Name, string Role);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record TeamCallToAction(string Text, string Url, CallToActionStyle Style = CallToActionStyle.Secondary);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record TeamResource(string Name, string Url);
