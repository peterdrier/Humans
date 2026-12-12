using Humans.Base.Authorization;
using Humans.Debug.Models;
using Humans.Debug.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Debug.Controllers;

/// <summary>The screen rules as pictures: a do and a don't for each rule tagged <c>look</c>, one rules-file section per page.</summary>
[Authorize(Policy = PolicyNames.AdminOnly)]
[Route("Debug/ScreenRules")]
internal sealed class ScreenRulesController : Controller
{
    [HttpGet("{section?}")]
    public IActionResult Index(string? section)
    {
        var sections = ScreenRulesFile.Sections;
        var current = section is null
            ? sections[0]
            : sections.FirstOrDefault(s => string.Equals(s.Slug, section, StringComparison.Ordinal));
        if (current is null)
            return NotFound();

        return View(new ScreenRulesPageViewModel { Sections = sections, Current = current });
    }
}
