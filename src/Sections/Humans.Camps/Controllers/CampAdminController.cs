using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

using Humans.Base.Authorization;
using Humans.Users.Contracts;

namespace Humans.Camps.Controllers;

[Authorize(Policy = CampsPolicies.Read)]
[Route("Barrios/Admin")]
[Route("Camps/Admin")]
internal sealed class CampAdminController(
    ICampManagement campService,
    ICampRoleService campRoleService,
    CampAdminPageBuilder campAdminPageBuilder,
    CampCsvExportBuilder campCsvExportBuilder,
    IUserService userService,
    ILogger<CampAdminController> logger) : HumansControllerBase(userService)
{
    [HttpGet("")]
    public async Task<IActionResult> Index()
    {
        return View(await campAdminPageBuilder.BuildAsync());
    }

    [HttpPost("Approve/{seasonId:guid}")]
    [Authorize(Policy = CampsPolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Approve(Guid seasonId, string? notes)
    {
        var user = await GetCurrentUserInfoAsync();
        if (user is null) return Unauthorized();

        var result = await campService.ApproveSeasonAsync(seasonId, user.Id, notes);
        if (result.Succeeded)
        {
            SetSuccess("Season approved.");
        }
        else
        {
            logger.LogWarning("Failed to approve camp season {SeasonId} for admin {UserId}: {Reason}", seasonId, user.Id, result.ErrorMessage);
            SetError(result.ErrorMessage!);
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost("Reject/{seasonId:guid}")]
    [Authorize(Policy = CampsPolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reject(Guid seasonId, string notes)
    {
        var user = await GetCurrentUserInfoAsync();
        if (user is null) return Unauthorized();

        if (string.IsNullOrWhiteSpace(notes))
        {
            SetError("Rejection notes are required.");
            return RedirectToAction(nameof(Index));
        }

        var result = await campService.RejectSeasonAsync(seasonId, user.Id, notes);
        if (result.Succeeded)
        {
            SetSuccess("Season rejected.");
        }
        else
        {
            logger.LogWarning("Failed to reject camp season {SeasonId} for admin {UserId}: {Reason}", seasonId, user.Id, result.ErrorMessage);
            SetError(result.ErrorMessage!);
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost("OpenSeason/{eventSettingsId:guid}")]
    [Authorize(Policy = CampsPolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> OpenSeason(Guid eventSettingsId)
    {
        var user = await GetCurrentUserInfoAsync();
        if (user is null) return Unauthorized();

        await campService.OpenSeasonAsync(eventSettingsId, user.Id);
        SetSuccess("Camp registration opened.");
        // Posted from the /Settings#barrios tab, so post-redirect-get lands back there.
        return Redirect("/Settings#barrios");
    }

    [HttpPost("RegistrationInfo/{eventSettingsId:guid}")]
    [Authorize(Policy = CampsPolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RegistrationInfo(Guid eventSettingsId, string? registrationInfo)
    {
        var user = await GetCurrentUserInfoAsync();
        if (user is null) return Unauthorized();

        await campService.SetRegistrationInfoAsync(eventSettingsId, registrationInfo, user.Id);
        SetSuccess("Registration info saved.");
        return Redirect("/Settings#barrios");
    }

    [HttpPost("CloseSeason/{eventSettingsId:guid}")]
    [Authorize(Policy = CampsPolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CloseSeason(Guid eventSettingsId)
    {
        var user = await GetCurrentUserInfoAsync();
        if (user is null) return Unauthorized();

        await campService.CloseSeasonAsync(eventSettingsId, user.Id);
        SetSuccess("Camp registration closed.");
        // Posted from the /Settings#barrios tab, so post-redirect-get lands back there.
        return Redirect("/Settings#barrios");
    }

    [HttpPost("SetNameLockDate")]
    [Authorize(Policy = CampsPolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetNameLockDate([BindRequired] Guid eventSettingsId, string lockDate)
    {
        var user = await GetCurrentUserInfoAsync();
        if (user is null) return Unauthorized();
        if (!ModelState.IsValid) return BadRequest(ModelState);

        var parseResult = NodaTime.Text.LocalDatePattern.Iso.Parse(lockDate);
        if (!parseResult.Success)
        {
            SetError("Name lock date could not be read. Use year-month-day, like 2026-06-05.");
            return RedirectToAction(nameof(Index));
        }

        await campService.SetNameLockDateAsync(eventSettingsId, parseResult.Value, user.Id);
        SetSuccess(string.Create(CultureInfo.CurrentCulture, $"Name lock date set to {parseResult.Value}."));
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("SetCampSeasonEeSlotCount/{seasonId:guid}")]
    [Authorize(Policy = CampsPolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetCampSeasonEeSlotCount(
        Guid seasonId, [BindRequired] int slotCount)
    {
        var user = await GetCurrentUserInfoAsync();
        if (user is null) return Unauthorized();
        if (!ModelState.IsValid) return BadRequest(ModelState);

        var result = await campService.SetCampSeasonEeSlotCountAsync(
            seasonId, slotCount, user.Id);
        if (result.Succeeded)
        {
            SetSuccess($"EE slot count set to {slotCount}.");
        }
        else
        {
            logger.LogWarning(
                "Failed to set EE slot count on season {SeasonId} for actor {UserId}: {Reason}",
                seasonId, user.Id, result.ErrorMessage);
            SetError(result.ErrorMessage!);
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost("Reactivate/{seasonId:guid}")]
    [Authorize(Policy = CampsPolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reactivate(Guid seasonId, string? returnSlug)
    {
        var user = await GetCurrentUserInfoAsync();
        if (user is null) return Unauthorized();

        var result = await campService.ReactivateSeasonAsync(seasonId, actorUserId: user.Id);
        if (result.Succeeded)
        {
            SetSuccess("Season status updated.");
        }
        else
        {
            logger.LogWarning("Failed to reactivate camp season {SeasonId}: {Reason}", seasonId, result.ErrorMessage);
            SetError(result.ErrorMessage!);
        }

        if (!string.IsNullOrEmpty(returnSlug))
            return RedirectToAction(nameof(CampController.Details), "Camp", new { slug = returnSlug });
        return RedirectToAction(nameof(Index));
    }

    [HttpGet("Export")]
    [Authorize(Policy = CampsPolicies.Manage)]
    public async Task<IActionResult> ExportCamps()
    {
        var actor = await GetCurrentUserInfoAsync();
        if (actor is null) return Unauthorized();

        var export = await campCsvExportBuilder.BuildAsync(actor.Id);
        return File(export.Content, export.ContentType, export.FileName);
    }

    [HttpPost("Delete")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    public async Task<IActionResult> Delete([FromForm] Guid campId)
    {
        var user = await GetCurrentUserInfoAsync();
        if (user is null) return Unauthorized();

        var result = await campService.DeleteCampAsync(campId, actorUserId: user.Id);
        if (result.Succeeded)
        {
            SetSuccess("Camp deleted.");
        }
        else
        {
            logger.LogWarning("Failed to delete camp {CampId}: {Reason}", campId, result.ErrorMessage);
            SetError(result.ErrorMessage!);
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpGet("Roles")]
    public async Task<IActionResult> Roles()
    {
        var defs = (await campRoleService.ListDefinitionsAsync(includeDeactivated: true))
            .OrderBy(d => d.SortOrder).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var settings = await campService.GetSettingsAsync();
        var year = settings.PublicYear;
        CampRoleDefinitionListRowViewModel MapRow(CampRoleDefinitionInfo d) =>
            new(d.Id, d.Name, d.Slug, d.Description, d.SlotCount, d.MinimumRequired, d.SortOrder,
                string.IsNullOrWhiteSpace(d.Slug) ? null : campRoleService.BuildGroupKey(year, d.Slug));
        var active = defs.Where(d => d.IsActive).Select(MapRow).ToList();
        var deactivated = defs.Where(d => !d.IsActive).Select(MapRow).ToList();
        return View(new CampRoleDefinitionListViewModel
        {
            Active = active,
            Deactivated = deactivated,
            PublicYear = year,
        });
    }

    [HttpGet("Roles/{slug}")]
    public async Task<IActionResult> RolesDrillDown(string slug, Guid? eventSettingsId)
    {
        if (string.IsNullOrWhiteSpace(slug)) return NotFound();

        // Slugs are user-controlled and may be empty ("" = no group yet), so the GUID form stays reachable.
        var info = await campRoleService.GetDefinitionBySlugAsync(slug);
        if (info is null && Guid.TryParse(slug, out var roleId))
            info = await campRoleService.GetDefinitionByIdAsync(roleId);
        if (info is null) return NotFound();

        var settings = await campService.GetSettingsAsync();
        var events = settings.Events.OrderByDescending(e => e.GateOpeningDate).ToList();
        var resolvedEventId = eventSettingsId
            ?? settings.ActiveEventSettingsId
            ?? events.FirstOrDefault()?.EventSettingsId;
        if (resolvedEventId is null) return NotFound();

        var data = await campRoleService.BuildDrillDownAsync(info.Id, resolvedEventId.Value);
        if (data is null) return NotFound();

        var vm = new CampRoleDrillDownViewModel
        {
            Slug = data.Definition.Slug,
            RouteKey = string.IsNullOrWhiteSpace(data.Definition.Slug)
                ? data.Definition.Id.ToString()
                : data.Definition.Slug,
            RoleName = data.Definition.Name,
            Description = data.Definition.Description,
            SlotCount = data.Definition.SlotCount,
            MinimumRequired = data.Definition.MinimumRequired,
            Event = data.Event,
            GroupEmail = data.GroupEmail,
            EventOptions = events,
            Camps = data.Rows
                .OrderBy(r => r.CampName, StringComparer.OrdinalIgnoreCase)
                .Select(r => new CampRoleDrillDownCampRowViewModel(
                    r.CampName, r.CampSlug, r.Assignees
                        .OrderBy(a => a.AssignedAt)
                        .Select(a => a.UserId)
                        .ToList()))
                .ToList(),
        };
        return View("RoleDrillDown", vm);
    }

    [HttpGet("Roles/Create")]
    [Authorize(Policy = CampsPolicies.Manage)]
    public IActionResult CreateRole() => View("RoleForm", new CampRoleDefinitionFormViewModel());

    [HttpPost("Roles/Create")]
    [Authorize(Policy = CampsPolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateRole(CampRoleDefinitionFormViewModel form)
    {
        if (!ModelState.IsValid)
            return View("RoleForm", form);

        var user = await GetCurrentUserInfoAsync();
        if (user is null) return Unauthorized();

        try
        {
            var input = new CampRoleDefinitionInput(
                form.Name, form.Slug, form.Description, form.SlotCount, form.MinimumRequired, form.SortOrder);
            var result = await campRoleService.CreateDefinitionAsync(input, user.Id);
            if (!result.Succeeded)
            {
                logger.LogWarning("CreateRole rejected for actor {UserId}: {Reason}", user.Id, result.ErrorMessage);
                ModelState.AddModelError(string.Empty, result.ErrorMessage!);
                return View("RoleForm", form);
            }
            SetSuccess($"Created camp role '{form.Name}'.");
            return RedirectToAction(nameof(Roles));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "CreateRole failed.");
            ModelState.AddModelError(string.Empty, "Failed to create role definition.");
            return View("RoleForm", form);
        }
    }

    [HttpGet("Roles/{id:guid}/Edit")]
    [Authorize(Policy = CampsPolicies.Manage)]
    public async Task<IActionResult> EditRole(Guid id)
    {
        var def = await campRoleService.GetDefinitionByIdAsync(id);
        if (def is null) return NotFound();
        return View("RoleForm", new CampRoleDefinitionFormViewModel
        {
            Id = def.Id,
            Name = def.Name,
            Slug = def.Slug,
            Description = def.Description,
            SlotCount = def.SlotCount,
            MinimumRequired = def.MinimumRequired,
            SortOrder = def.SortOrder,
        });
    }

    [HttpPost("Roles/{id:guid}/Edit")]
    [Authorize(Policy = CampsPolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditRole(Guid id, CampRoleDefinitionFormViewModel form)
    {
        form.Id = id;
        if (!ModelState.IsValid)
            return View("RoleForm", form);

        var user = await GetCurrentUserInfoAsync();
        if (user is null) return Unauthorized();

        try
        {
            var input = new CampRoleDefinitionInput(
                form.Name, form.Slug, form.Description, form.SlotCount, form.MinimumRequired, form.SortOrder);
            var result = await campRoleService.UpdateDefinitionAsync(id, input, user.Id);
            if (result.Status == UpdateCampRoleDefinitionStatus.Updated)
            {
                SetSuccess(result.SuccessMessage);
                return RedirectToAction(nameof(Roles));
            }

            if (result.Status == UpdateCampRoleDefinitionStatus.NotFound)
            {
                return NotFound();
            }

            if (result.Status == UpdateCampRoleDefinitionStatus.Rejected)
            {
                logger.LogWarning("EditRole rejected for role {RoleId} by actor {UserId}: {Reason}", id, user.Id, result.ErrorMessage);
                ModelState.AddModelError(string.Empty, result.ErrorMessage!);
                return View("RoleForm", form);
            }

            throw new System.Diagnostics.UnreachableException($"Unexpected camp role update status '{result.Status}'.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "EditRole failed for {RoleId}.", id);
            ModelState.AddModelError(string.Empty, "Failed to update role definition.");
            return View("RoleForm", form);
        }
    }

    [HttpPost("Roles/{id:guid}/Deactivate")]
    [Authorize(Policy = CampsPolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeactivateRole(Guid id)
    {
        var user = await GetCurrentUserInfoAsync();
        if (user is null) return Unauthorized();

        var ok = await campRoleService.DeactivateDefinitionAsync(id, user.Id);
        if (!ok) return NotFound();
        SetSuccess("Camp role deactivated.");
        return RedirectToAction(nameof(Roles));
    }

    [HttpPost("Roles/{id:guid}/Reactivate")]
    [Authorize(Policy = CampsPolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReactivateRole(Guid id)
    {
        var user = await GetCurrentUserInfoAsync();
        if (user is null) return Unauthorized();

        var ok = await campRoleService.ReactivateDefinitionAsync(id, user.Id);
        if (!ok) return NotFound();
        SetSuccess("Camp role reactivated.");
        return RedirectToAction(nameof(Roles));
    }

    [HttpPost("SeedSystemRoles")]
    [Authorize(Policy = CampsPolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SeedSystemRoles()
    {
        var user = await GetCurrentUserInfoAsync();
        if (user is null) return Unauthorized();

        var definitionsCreated = await campRoleService.SeedSystemRolesAsync(user.Id);
        SetSuccess($"System roles: {definitionsCreated} created.");
        return RedirectToAction(nameof(Index));
    }
}
