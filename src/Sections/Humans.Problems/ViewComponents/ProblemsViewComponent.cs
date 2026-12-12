using Humans.Problems.Services;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Problems.ViewComponents;

internal sealed class ProblemsViewComponent(ProblemsProvider problems) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        var result = await problems.GetProblemsAsync(HttpContext.RequestAborted);
        return result.Problems.Count == 0 && !result.Incomplete ? Content(string.Empty) : View(result);
    }
}
