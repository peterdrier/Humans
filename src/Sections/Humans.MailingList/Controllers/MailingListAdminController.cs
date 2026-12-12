using Humans.Base.Authorization;
using Humans.Base.Controllers;
using Humans.MailingList.Models;
using Humans.MailingList.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Humans.MailingList.Controllers;

[Authorize(Policy = PolicyNames.AdminOnly)]
[Route("MailingList/Admin")]
internal sealed class MailingListAdminController(
    IUserService users,
    IAudienceSegmentationService audienceService) : HumansControllerBase(users)
{
    [HttpGet("Audience")]
    public async Task<IActionResult> Audience(int? year)
    {
        var segmentation = await audienceService.GetAudienceSegmentationAsync(year);

        var model = new AudienceSegmentationViewModel
        {
            TotalAccounts = segmentation.TotalAccounts,
            WithTicket = segmentation.WithTicket,
            WithProfile = segmentation.WithProfile,
            WithBoth = segmentation.WithBoth,
            WithNeither = segmentation.WithNeither,
            AvailableYears = segmentation.AvailableYears.OrderByDescending(availableYear => availableYear).ToList(),
            SelectedYear = segmentation.SelectedYear,
        };

        return View(model);
    }
}
