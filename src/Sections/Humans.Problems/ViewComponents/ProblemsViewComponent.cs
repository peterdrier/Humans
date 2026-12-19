using Humans.Problems.Services;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Problems.ViewComponents;

/// <summary>The badge a problem's severity shows.</summary>
internal enum ProblemUrgency { Urgent, NeedsAttention }

internal sealed class ProblemsViewComponent(ProblemsProvider problems) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        var result = await problems.GetProblemsAsync();
        return result.Problems.Count == 0 && !result.Incomplete ? Content(string.Empty) : View(result);
    }
}
