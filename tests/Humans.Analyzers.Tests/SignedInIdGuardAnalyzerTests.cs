using AwesomeAssertions;

namespace Humans.Analyzers.Tests;

public class SignedInIdGuardAnalyzerTests
{
    private const string Source = """
        using System;

        namespace Humans.Base.Controllers
        {
            public interface IActionResult { }

            public abstract class Controller
            {
                protected IActionResult Challenge() => null!;
                protected IActionResult NotFound() => null!;
                protected IActionResult Unauthorized() => null!;
                protected IActionResult Forbid() => null!;
            }

            public abstract class HumansControllerBase : Controller
            {
                protected Guid? GetCurrentUserId() => null;
            }

            public abstract class ApiControllerBase : Controller
            {
                protected Guid? GetCurrentUserId() => null;
            }
        }

        namespace Humans.Teams.Controllers
        {
            using Humans.Base.Controllers;

            internal sealed class TeamController : HumansControllerBase
            {
                public IActionResult A() { if (GetCurrentUserId() is not { } id) return NotFound(); return Challenge(); }
                public IActionResult B()
                {
                    if (GetCurrentUserId() is not { } id)
                    {
                        return Unauthorized();
                    }
                    return Challenge();
                }
                public (IActionResult?, Guid) C() { if (GetCurrentUserId() is not { } id) return (Forbid(), default); return (null, id); }
                public IActionResult D() { if (GetCurrentUserId() is not { } id) return Challenge(); return NotFound(); }
            }

            internal sealed class TeamApiController : ApiControllerBase
            {
                public IActionResult E() { if (GetCurrentUserId() is not { } id) return Unauthorized(); return NotFound(); }
            }
        }
        """;

    [HumansFact]
    public async Task Analyze_GuardAnswersOtherThanChallenge_Fires()
    {
        var diagnostics = await AnalyzerTestHarness.RunAsync(new SignedInIdGuardAnalyzer(), "Humans.Teams", Source);

        diagnostics.Select(d => d.Location.GetLineSpan().StartLinePosition.Line).Should().BeEquivalentTo([31, 36, 40]);
    }
}
