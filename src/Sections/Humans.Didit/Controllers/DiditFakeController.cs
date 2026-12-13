using Humans.Base.Controllers;
using Humans.Didit.Contracts;
using Humans.Didit.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NodaTime.Text;

namespace Humans.Didit.Controllers;

/// <summary>
/// The fake's stand-in for Didit's hosted page. 404 wherever the real client runs, and for a session started by
/// someone else. English only: it never serves a real member.
/// </summary>
[Authorize]
[Route("Didit/Fake")]
internal sealed class DiditFakeController(IDiditService didit, IUserService users) : HumansControllerBase(users)
{
    [HttpGet("{sessionId}")]
    public IActionResult Index(string sessionId) =>
        Own(sessionId) is null ? NotFound() : View((object)sessionId);

    [HttpPost("{sessionId}")]
    [ValidateAntiForgeryToken]
    public IActionResult Complete(string sessionId, DiditStatus status, string? birthDate, bool nameMatches)
    {
        if (Own(sessionId) is null || didit is not FakeDiditService fake) return NotFound();
        var parsed = LocalDatePattern.Iso.Parse(birthDate ?? "");
        var back = fake.Complete(sessionId, status, parsed.Success ? parsed.Value : null, !nameMatches);
        return back is null ? NotFound() : Redirect(back.AbsoluteUri);
    }

    private DiditSessionRequest? Own(string sessionId) =>
        didit is FakeDiditService fake && fake.Find(sessionId) is { } request && request.UserId == GetCurrentUserId()
            ? request
            : null;
}
