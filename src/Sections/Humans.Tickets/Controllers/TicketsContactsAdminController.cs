using Humans.Tickets.Contracts;
using Humans.Tickets.Services;
using Humans.Tickets.Services.Dtos;
using Humans.Base.Controllers;
using Humans.Tickets.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Humans.Users.Contracts;

namespace Humans.Tickets.Controllers;

[Authorize(Policy = TicketsPolicies.Read)]
[Route("Tickets/Admin/Contacts")]
internal sealed class TicketsContactsAdminController(
    IAttendeeContactImportService import,
    IUserService userService) : HumansControllerBase(userService)
{
    [HttpGet("")]
    public async Task<IActionResult> Index()
    {
        var plan = await import.BuildPlanAsync();
        var rows = plan.Decisions
            .OrderBy(d => d.Outcome switch
            {
                AttendeeImportOutcome.AmbiguousEmailMatches => 0,
                AttendeeImportOutcome.DeleteUnverifiedThenCreate => 1,
                AttendeeImportOutcome.CreateNewUser => 2,
                AttendeeImportOutcome.AttachVerified => 3,
                AttendeeImportOutcome.SkipNoEmail => 4,
                AttendeeImportOutcome.SkipVoided => 5,
                _ => 99,
            })
            .ThenBy(d => d.Email, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return View("~/Views/Tickets/Admin/Contacts.cshtml",
            new ContactImportPreviewViewModel(plan, rows));
    }

    [HttpPost("Apply")]
    [Authorize(Policy = TicketsPolicies.Manage)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Apply(
        [FromForm(Name = "selected")] Guid[]? selected)
    {
        if (selected is null || selected.Length == 0)
        {
            SetError("Select at least one attendee before applying.");
            return RedirectToAction(nameof(Index));
        }

        var actor = await GetCurrentUserInfoAsync();
        if (actor is null)
        {
            SetError("Could not resolve current user.");
            return RedirectToAction(nameof(Index));
        }

        var fresh = await import.BuildPlanAsync();
        var result = await import.ApplyAsync(fresh, new HashSet<Guid>(selected), actor.Id);
        SetInfo($"Attendee contact import: {result.FormatSummary()}");
        return RedirectToAction(nameof(Index));
    }

}
