using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Humans.Audit.Contracts;
using Humans.Base.Extensions;
using Humans.Permissions.Contracts;
using Humans.Teams.Authorization;
using Humans.Teams.Contracts;
using Humans.Teams.Domain;
using Humans.Teams.Models;
using Humans.Teams.Services;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Humans.Teams.Mcp;

internal enum TeamManageAction
{
    [JsonStringEnumMemberName("add")] Add,
    [JsonStringEnumMemberName("edit")] Edit,
    [JsonStringEnumMemberName("page")] Page,
}

[McpServerToolType]
[Authorize(Policy = TeamsManagerPolicy.Name)]
internal sealed class TeamManagerTool(ITeamManagementService teams, IPermissionService permissions,
    IAuthorizationService authorization, IAuditLogService audit)
{
    [McpServerTool(Name = "team_manage", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Add/edit: TeamsAdmin. Page: team managers. Omitted keeps; empty clears.")]
    public async Task<TeamChanged> ManageAsync(
        RequestContext<CallToolRequestParams> context,
        TeamManageAction action,
        [Description("Slug or id; not for add.")] string? team = null,
        string? name = null,
        string? description = null,
        [Description("Add only: department slug or id.")] string? parent = null,
        [Description("Page only: Markdown.")] string? content = null,
        [Description("Page only: [{text,url,style:Primary|Secondary}]; [] clears.")] List<TeamCallToAction>? links = null,
        CancellationToken ct = default)
    {
        var user = context.User ?? throw new McpException("Sign in first.");
        var actor = user.GetUserId() ?? throw new McpException("Sign in first.");
        if (action == TeamManageAction.Page)
        {
            if (name is not null || description is not null || parent is not null)
                throw new McpException("Page accepts content and links only.");
            var found = await FindAsync(team, ct);
            if (!await permissions.HasAsync(actor, TeamsPermissions.Manage, TeamOwner.Of(found.Id), ct))
                throw new McpException("You may not manage this team.");
            return await PageAsync(found, content, links, actor, ct);
        }

        if (!(await authorization.AuthorizeAsync(user, TeamsPolicies.Manage)).Succeeded)
            throw new McpException("Only TeamsAdmin or Admin may add or edit teams.");
        if (content is not null || links is not null)
            throw new McpException("Use page for content and links.");
        switch (action)
        {
            case TeamManageAction.Add:
                if (team is not null) throw new McpException("Add does not take team.");
                Validate(new CreateTeamViewModel { Name = name ?? "", Description = description });
                var department = parent is null ? null : await FindAsync(parent, ct);
                return await ChangedAsync(await teams.CreateTeamWithGoogleGroupAsync(name!, description, true,
                    department?.Id, cancellationToken: ct), TeamsAuditActions.TeamCreated, actor);
            case TeamManageAction.Edit:
                if (parent is not null) throw new McpException("Parent is for add only.");
                if (name is null && description is null) throw new McpException("Give name or description.");
                var current = await FindAsync(team, ct);
                var editedName = name ?? current.Name;
                var editedDescription = description ?? current.Description;
                Validate(new EditTeamViewModel { Name = editedName, Description = editedDescription });
                return await ChangedAsync(await teams.UpdateTeamAsync(current.Id, editedName, editedDescription,
                    current.RequiresApproval, current.IsActive, current.ParentTeamId, current.GoogleGroupPrefix,
                    current.CustomSlug, cancellationToken: ct), TeamsAuditActions.TeamUpdated, actor);
            default:
                throw new McpException("Unknown action.");
        }
    }

    private async Task<TeamChanged> PageAsync(TeamInfo team, string? content, List<TeamCallToAction>? links, Guid actor, CancellationToken ct)
    {
        if (content is null && links is null) throw new McpException("Give content or links.");
        if (links?.Any(link => link == null) == true) throw new McpException("Each link needs text and a URL.");
        var model = new EditTeamPageViewModel
        {
            PageContent = content ?? team.PageContent,
            IsPublicPage = team.IsPublicPage,
            ShowCoordinatorsOnPublicPage = team.ShowCoordinatorsOnPublicPage,
            CallsToAction = links is null
                ? (team.CallsToAction ?? []).Select(c => new CallToActionViewModel { Text = c.Text, Url = c.Url, Style = c.Style }).ToList()
                : links.Select(c => new CallToActionViewModel { Text = c.Text, Url = c.Url, Style = c.Style }).ToList(),
        };
        Validate(model);
        foreach (var link in model.CallsToAction)
        {
            Validate(link);
            if (string.IsNullOrWhiteSpace(link.Text) || string.IsNullOrWhiteSpace(link.Url) || !Enum.IsDefined(link.Style))
                throw new McpException("Each link needs text, URL and a valid style.");
        }
        var result = await teams.UpdateTeamPageContentAsync(team.Id, model.PageContent,
            model.CallsToAction.Select(c => new TeamPageCallToActionInput(c.Text, c.Url, c.Style)).ToList(),
            model.IsPublicPage, model.ShowCoordinatorsOnPublicPage, actor, ct);
        if (!result.Succeeded) throw new McpException(result.ErrorMessage ?? "Page update failed.");
        return new(team.Id, team.Name, team.Slug);
    }

    private async Task<TeamInfo> FindAsync(string? value, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new McpException("Give a team slug or id.");
        return (Guid.TryParse(value, out var id) ? await teams.GetTeamAsync(id, ct) : await teams.GetTeamBySlugAsync(value, ct))
            ?? throw new McpException("No such team.");
    }

    private async Task<TeamChanged> ChangedAsync(TeamUpdateResult result, AuditActionDefinition action, Guid actor)
    {
        if (!result.Succeeded) throw new McpException(result.ErrorMessage ?? $"Team update refused: {result.Conflict}.");
        var team = result.Team!;
        await audit.LogAsync(action, nameof(Team), team.Id, $"Team {team.Name} saved through MCP.", actor);
        return new(team.Id, team.Name, team.Slug, result.GroupWarning);
    }

    private static void Validate(object model)
    {
        var errors = new List<ValidationResult>();
        if (!Validator.TryValidateObject(model, new ValidationContext(model), errors, validateAllProperties: true))
            throw new McpException(string.Join(' ', errors.Select(e => e.ErrorMessage)));
    }
}

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record TeamChanged(Guid Id, string Name, string Slug, string? Warning = null);