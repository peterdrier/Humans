using Humans.Google.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Humans.Teams.Services;
using Microsoft.Extensions.Localization;
using Humans.Tickets.Contracts;
using Humans.Base.Extensions;
using Humans.Base.Models;
using Humans.Teams.Models;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;
using Humans.Base.Authorization;
using NodaTime.Text;
using Humans.Settings.Contracts;

namespace Humans.Teams.Controllers;

[Authorize]
[Route("Teams/{slug}")]
internal sealed class TeamAdminController(
    ITeamManagementService teamService,
    ITeamResourceService teamResourceService,
    IUserService userService,
    IEmailProvisioningService emailProvisioningService,
    IAuthorizationService authorizationService,
    ILogger<TeamAdminController> logger,
    IStringLocalizer<TeamsResource> localizer,
    ITicketService tickets,
    ISettingsService settings)
    : HumansTeamControllerBase(userService, teamService, authorizationService)
{
    private readonly TeamMembersPageBuilder _membersPageBuilder = new(teamService, teamResourceService, userService);
    private readonly ITeamManagementService _teamService = teamService;
    private readonly IUserService _userService = userService;
    private readonly ITicketService _tickets = tickets;

    [HttpPost("Requests/{requestId}/Approve")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ApproveRequest(string slug, Guid requestId, ApproveRejectRequestModel model)
    {
        var (teamError, userId, team) = await ResolveTeamManagementAsync(slug);
        if (teamError is not null)
        {
            return teamError;
        }

        if (!ModelState.IsValid)
        {
            logger.LogWarning("Rejected invalid join request approval form for request {RequestId} in team {TeamId} by user {UserId}",
                requestId, team.Id, userId);
            return BadRequest(ModelState);
        }

        var result = await _teamService.ApproveJoinRequestAsync(requestId, model.Notes);
        if (result.Succeeded)
        {
            SetSuccess(localizer["Teams_TeamAdmin_RequestApproved"].Value);
        }
        else
        {
            logger.LogWarning("Failed to approve join request {RequestId} for team {TeamId} by user {UserId}: {Reason}",
                requestId, team.Id, userId, result.Refusal);
            SetError(result.Refusal!);
        }

        return RedirectToAction(nameof(Members), new { slug });
    }

    [HttpPost("Requests/{requestId}/Reject")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RejectRequest(string slug, Guid requestId, ApproveRejectRequestModel model)
    {
        var (teamError, userId, team) = await ResolveTeamManagementAsync(slug);
        if (teamError is not null)
        {
            return teamError;
        }

        if (!ModelState.IsValid)
        {
            logger.LogWarning("Rejected invalid join request rejection form for request {RequestId} in team {TeamId} by user {UserId}",
                requestId, team.Id, userId);
            return BadRequest(ModelState);
        }

        var result = await _teamService.RejectJoinRequestAsync(requestId, model.Notes);
        if (result.Succeeded)
        {
            SetSuccess(localizer["Teams_TeamAdmin_RequestRejected"].Value);
        }
        else
        {
            logger.LogWarning("Failed to reject join request {RequestId} for team {TeamId} by user {UserId}: {Reason}",
                requestId, team.Id, userId, result.ErrorKey ?? result.Refusal);
            SetError(result.ErrorKey is { } errorKey ? localizer[errorKey].Value : result.Refusal!);
        }

        return RedirectToAction(nameof(Members), new { slug });
    }

    [HttpGet("Members")]
    public async Task<IActionResult> Members(string slug, int page = 1)
    {
        if (page < 1) page = 1;
        var (teamError, userId, team, canManage) = await ResolveTeamViewAsync(slug);
        if (teamError is not null)
        {
            return teamError;
        }

        var viewModel = await _membersPageBuilder.BuildAsync(
            team, userId, canManage, page);

        return View(viewModel);
    }

    /// <summary>
    /// The policy narrows <see cref="HumansTeamControllerBase.ResolveTeamViewAsync"/>, which also passes
    /// coordinators, to Board or Admin. The read resolver is what lets Board through: Board holds no team-management right.
    /// </summary>
    [HttpGet("Roster")]
    [Authorize(Policy = PolicyNames.BoardOrAdmin)]
    public async Task<IActionResult> Roster(string slug)
    {
        var (teamError, _, team, _) = await ResolveTeamViewAsync(slug);
        if (teamError is not null)
        {
            return teamError;
        }

        var members = team.Members;
        var infos = await _userService.GetUserInfosAsync(
            members.Select(m => m.UserId));

        // The table's headers re-sort client-side from here.
        var rows = members
            .Select(m => new TeamRosterRowViewModel(
                m.UserId,
                infos.GetValueOrDefault(m.UserId)?.FullName ?? string.Empty,
                m.JoinedAt))
            .OrderBy(r => r.LegalName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return View(new TeamRosterViewModel(team.Name, team.Slug, rows));
    }

    [HttpPost("Members/{userId}/Remove")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RemoveMember(string slug, Guid userId)
    {
        var (teamError, actorId, team) = await ResolveTeamManagementAsync(slug);
        if (teamError is not null)
        {
            return teamError;
        }

        var result = await _teamService.RemoveMemberAsync(team.Id, userId);
        if (result.ErrorKey is { } errorKey)
        {
            logger.LogWarning("Refused member removal {MemberUserId} from team {TeamId} by user {UserId}: {ErrorKey}", userId, team.Id, actorId, errorKey);
            SetError(localizer[errorKey].Value);
        }
        else
            SetSuccess(localizer["Teams_TeamAdmin_MemberRemoved"].Value);

        return RedirectToAction(nameof(Members), new { slug });
    }

    [HttpPost("Members/Add")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddMember(string slug, AddMemberModel model)
    {
        var (teamError, userId, team) = await ResolveTeamManagementAsync(slug);
        if (teamError is not null)
        {
            return teamError;
        }

        // google_sync_outbox's FK rejects Guid.Empty.
        if (model.UserId == Guid.Empty)
        {
            SetError("Select a user to add.");
            return RedirectToAction(nameof(Members), new { slug });
        }

        var result = await _teamService.AddMemberToTeamAsync(team.Id, model.UserId);
        if (result.Refusal is { } refusal)
        {
            logger.LogWarning("Refused member addition {MemberUserId} to team {TeamId} by user {UserId}: {Reason}", model.UserId, team.Id, userId, refusal);
            SetError(refusal);
        }
        else
            SetSuccess(localizer["Teams_TeamAdmin_MemberAdded"].Value);

        return RedirectToAction(nameof(Members), new { slug });
    }

    [HttpPost("Members/{userId}/ProvisionEmail")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ProvisionEmail(string slug, Guid userId, string emailPrefix)
    {
        var (teamError, actorId, team) = await ResolveTeamManagementAsync(slug);
        if (teamError is not null)
        {
            return teamError;
        }

        if (string.IsNullOrWhiteSpace(emailPrefix))
        {
            SetError("Email prefix is required.");
            return RedirectToAction(nameof(Members), new { slug });
        }

        var result = await emailProvisioningService.ProvisionNobodiesEmailAsync(
            userId, emailPrefix, team.Id);

        if (!result.Success)
        {
            SetError(result.ErrorMessage ?? "Provisioning failed.");
        }
        else
        {

            if (result.WarningMessage is not null)
            {
                SetInfo(result.WarningMessage);
            }
            else
            {
                SetSuccess($"Account {result.FullEmail} provisioned and linked. Credentials email queued for {result.RecoveryEmail}.");
            }
        }

        return RedirectToAction(nameof(Members), new { slug });
    }

    [HttpGet("Members/Search")]
    public async Task<IActionResult> SearchUsers(string slug, string q)
    {
        var (teamError, _, team) = await ResolveTeamManagementAsync(slug);
        if (teamError is not null)
        {
            return teamError;
        }

        if (!q.HasSearchTerm())
        {
            return Json(Array.Empty<HumanLookupSearchResult>());
        }

        // Name-only: team admins aren't global admins, so no contact-data search. Uncapped and relevance-ranked, so the
        // target can't fall outside an arbitrary cap.
        var results = await _userService.SearchUsersAsync(
            q, PersonSearchFields.Name, limit: int.MaxValue);

        var existingMemberIds = team.Members.Select(m => m.UserId).ToHashSet();

        var filtered = results
            .Where(r => !existingMemberIds.Contains(r.UserId))
            .OrderByRelevance()
            .Select(r => new HumanLookupSearchResult(r.UserId, r.BurnerName))
            .ToList();

        return Json(filtered);
    }

    [HttpGet("EditPage")]
    public async Task<IActionResult> EditPage(string slug)
    {
        var (teamError, _, team) = await ResolveTeamManagementAsync(slug);
        if (teamError is not null)
            return teamError;

        var ctas = (team.CallsToAction ?? [])
            .Select(c => new CallToActionViewModel { Text = c.Text, Url = c.Url, Style = c.Style })
            .ToList();
        while (ctas.Count < 3)
            ctas.Add(new CallToActionViewModel { Style = ctas.Count == 0 ? CallToActionStyle.Primary : CallToActionStyle.Secondary });

        var viewModel = new EditTeamPageViewModel
        {
            TeamId = team.Id,
            Slug = team.Slug,
            TeamName = await GetTeamDisplayNameAsync(team),
            IsPublicPage = team.IsPublicPage,
            ShowCoordinatorsOnPublicPage = team.ShowCoordinatorsOnPublicPage,
            CanBePublic = team.CanBePublic,
            PageContent = team.PageContent,
            CallsToAction = ctas,
        };

        return View(viewModel);
    }

    [HttpPost("EditPage")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditPage(string slug, EditTeamPageViewModel model)
    {
        var (teamError, userId, team) = await ResolveTeamManagementAsync(slug);
        if (teamError is not null)
            return teamError;

        if (!ModelState.IsValid)
        {
            logger.LogWarning("Rejected malformed team page update for team {TeamId} by user {UserId}", team.Id, userId);
            await PopulateEditTeamPageModelAsync(model, team);
            return View(model);
        }

        var result = await _teamService.UpdateTeamPageContentAsync(
            team.Id,
            model.PageContent,
            [.. model.CallsToAction.Select(c => new TeamPageCallToActionInput(c.Text, c.Url, c.Style))],
            model.IsPublicPage,
            model.ShowCoordinatorsOnPublicPage);

        if (result.Succeeded)
        {
            SetSuccess(localizer["Teams_EditTeamPage_Saved"].Value);
            return RedirectToAction(nameof(TeamController.Details), "Team", new { slug });
        }

        ModelState.AddModelError("", result.ErrorMessage ?? "Failed to update team page.");
        await PopulateEditTeamPageModelAsync(model, team);
        return View(model);
    }

    [HttpGet("EarlyEntry")]
    public async Task<IActionResult> EarlyEntry(string slug)
    {
        var (teamError, _, team) = await ResolveEarlyEntryManagementAsync(slug);
        if (teamError is not null)
        {
            return teamError;
        }

        if (!team.EarlyEntryEnabled)
        {
            return NotFound();
        }

        var vm = await BuildEarlyEntryPageAsync(team);
        return View(vm);
    }

    [HttpPost("EarlyEntry/Add")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddEarlyEntry(string slug, AddTeamEarlyEntryInput input)
    {
        var (teamError, userId, team) = await ResolveEarlyEntryManagementAsync(slug);
        if (teamError is not null)
        {
            return teamError;
        }

        if (!team.EarlyEntryEnabled)
        {
            return NotFound();
        }

        if (!ModelState.IsValid)
            return View(nameof(EarlyEntry), await BuildEarlyEntryPageAsync(team));

        var parsed = LocalDatePattern.Iso.Parse(input.EntryDate);
        if (!parsed.Success)
        {
            ModelState.AddModelError(nameof(input.EntryDate), "Enter a valid date (yyyy-MM-dd).");
            return View(nameof(EarlyEntry), await BuildEarlyEntryPageAsync(team));
        }

        var result = await _teamService.AddEarlyEntryGrantAsync(
            team.Id, input.UserId, parsed.Value, input.ProjectName, input.EventSettingsId.GetValueOrDefault());
        if (result.Refusal is { } refusal)
        {
            logger.LogWarning("Early entry grant refused for team {TeamId} by user {UserId}: {Reason}", team.Id, userId, refusal);
            SetError(refusal);
        }
        else
            SetSuccess("Early entry granted.");

        return RedirectToAction(nameof(EarlyEntry), new { slug });
    }

    [HttpPost("EarlyEntry/Edit")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditEarlyEntry(string slug, EditTeamEarlyEntryInput input)
    {
        var (teamError, userId, team) = await ResolveEarlyEntryManagementAsync(slug);
        if (teamError is not null)
        {
            return teamError;
        }

        if (!team.EarlyEntryEnabled)
        {
            return NotFound();
        }

        if (!ModelState.IsValid)
            return View(nameof(EarlyEntry), await BuildEarlyEntryPageAsync(team));

        var parsed = LocalDatePattern.Iso.Parse(input.EntryDate);
        if (!parsed.Success)
        {
            ModelState.AddModelError(nameof(input.EntryDate), "Enter a valid date (yyyy-MM-dd).");
            return View(nameof(EarlyEntry), await BuildEarlyEntryPageAsync(team));
        }

        var result = await _teamService.EditEarlyEntryGrantAsync(
            team.Id, input.GrantId, parsed.Value, input.ProjectName, input.EventSettingsId.GetValueOrDefault());
        if (result.Refusal is { } refusal)
        {
            logger.LogWarning("Early entry update refused for grant {GrantId} in team {TeamId} by user {UserId}: {Reason}", input.GrantId, team.Id, userId, refusal);
            SetError(refusal);
        }
        else
            SetSuccess("Early entry updated.");

        return RedirectToAction(nameof(EarlyEntry), new { slug });
    }

    [HttpPost("EarlyEntry/Remove")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RemoveEarlyEntry(string slug, Guid grantId)
    {
        var (teamError, userId, team) = await ResolveEarlyEntryManagementAsync(slug);
        if (teamError is not null)
        {
            return teamError;
        }

        if (!team.EarlyEntryEnabled)
        {
            return NotFound();
        }

        var result = await _teamService.RemoveEarlyEntryGrantAsync(team.Id, grantId);
        if (result.Refusal is { } refusal)
        {
            logger.LogWarning("Early entry removal refused for grant {GrantId} in team {TeamId} by user {UserId}: {Reason}", grantId, team.Id, userId, refusal);
            SetError(refusal);
        }
        else
            SetSuccess("Early entry revoked.");

        return RedirectToAction(nameof(EarlyEntry), new { slug });
    }

    [HttpGet("EarlyEntry/LookupTicket")]
    public async Task<IActionResult> LookupTicket(string slug, string? q)
    {
        var (teamError, _, team) = await ResolveEarlyEntryManagementAsync(slug);
        if (teamError is not null)
        {
            return teamError;
        }

        if (!team.EarlyEntryEnabled)
        {
            return NotFound();
        }

        var hit = await _tickets.FindCurrentEventAttendeeByBarcodeAsync(q);

        var matched = hit?.MatchedUserId is { } id
            ? await _userService.GetUserInfoAsync(id)
            : null;

        var detailLabel = localizer["Teams_TeamAdmin_TicketLabel", hit?.Barcode ?? string.Empty].Value;
        return Json(BuildTicketLookupRows(hit, matched, detailLabel));
    }

    private async Task<TeamEarlyEntryPageViewModel> BuildEarlyEntryPageAsync(TeamInfo team)
    {
        var events = await settings.GetAllEventSettingsAsync();
        var activeEvent = settings.GetActiveEventSettings();
        var grants = await _teamService.GetEarlyEntryGrantsForTeamAsync(team.Id);
        var rows = grants
            .Select(g => new TeamEarlyEntryRowViewModel
            {
                GrantId = g.Id,
                UserId = g.UserId,
                EventSettingsId = g.EventSettingsId,
                EntryDate = g.EntryDate,
                ProjectName = g.ProjectName,
            })
            .OrderBy(r => r.ProjectName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.EntryDate)
            .ToList();

        return new TeamEarlyEntryPageViewModel
        {
            Slug = team.Slug,
            TeamName = team.Name,
            Grants = rows,
            Events = [.. events.Where(e => e.Status != EventSettingsStatus.Deleted)
                .OrderByDescending(e => e.GateOpeningDate).ThenBy(e => e.EventName, StringComparer.OrdinalIgnoreCase)],
            ActiveEventSettingsId = activeEvent?.Id,
        };
    }

    /// <summary>
    /// A row only when the attendee is paired to a human who still resolves and is active; otherwise empty, so the
    /// picker shows only name matches.
    /// </summary>
    internal static List<HumanLookupSearchResult> BuildTicketLookupRows(
        TicketAttendeeInfo? hit, UserInfo? matchedUser, string detailLabel)
    {
        if (hit?.MatchedUserId is null || matchedUser is null || !matchedUser.IsActive)
        {
            return [];
        }

        return
        [
            new HumanLookupSearchResult(
                matchedUser.Id, matchedUser.BurnerName, detailLabel, matchedUser.ProfilePictureUrl),
        ];
    }

    private async Task PopulateEditTeamPageModelAsync(EditTeamPageViewModel model, TeamInfo team)
    {
        model.Slug = team.Slug;
        model.TeamName = await GetTeamDisplayNameAsync(team);
        model.CanBePublic = team.CanBePublic;
    }

    private async Task<string> GetTeamDisplayNameAsync(TeamInfo team)
    {
        var parent = team.ParentTeamId is { } parentId
            ? await _teamService.GetTeamAsync(parentId)
            : null;
        return parent is not null ? $"{parent.Name} - {team.Name}" : team.Name;
    }
}
