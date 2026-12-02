using Humans.Governance.Services;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Governance.ViewComponents;

/// <summary>
/// The pull request behind an agenda item's information link, folded under the item. Renders nothing for any
/// other link, or when GitHub cannot be read: the item's plain link still stands.
/// </summary>
internal sealed class PullRequestPreviewViewComponent(GitHubPullRequestSource pullRequests) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(string? url)
    {
        var preview = await pullRequests.FindAsync(url, HttpContext.RequestAborted);
        return preview is null ? Content(string.Empty) : View(preview);
    }
}
