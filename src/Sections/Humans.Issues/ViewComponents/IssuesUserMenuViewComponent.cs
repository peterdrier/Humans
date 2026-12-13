using Humans.Issues.Services;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Issues.ViewComponents;

/// <summary>Reads the caller's current actionable count through the section service.</summary>
internal sealed class IssuesUserMenuViewComponent(IIssuesService issuesService) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync() => View(await issuesService.GetActionableCountAsync());
}
