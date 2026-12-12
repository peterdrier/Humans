using AwesomeAssertions;

namespace Humans.Analyzers.Tests;

public class TempDataMessageAnalyzerTests
{
    private const string Source = """
        using System.Collections.Generic;

        namespace Humans.Base.Controllers
        {
            public abstract class Controller
            {
                public IDictionary<string, object?> TempData { get; } = new Dictionary<string, object?>();
            }

            public abstract class HumansControllerBase : Controller
            {
                protected void SetSuccess(string message) => TempData["SuccessMessage"] = message;
            }
        }

        namespace Humans.Teams.Controllers
        {
            using Humans.Base.Controllers;

            internal sealed class TeamController : HumansControllerBase
            {
                private const string ErrorKey = "ErrorMessage";

                public void Save()
                {
                    TempData["SuccessMessage"] = "Saved";
                    TempData[ErrorKey] = "Failed";
                    TempData["Banner"] = "Other";
                    _ = TempData["InfoMessage"];
                }
            }
        }
        """;

    [HumansFact]
    public async Task Analyze_ControllerWritesMessageKey_Fires()
    {
        var diagnostics = await AnalyzerTestHarness.RunAsync(new TempDataMessageAnalyzer(), "Humans.Teams", Source);

        diagnostics.Should().HaveCount(2);
        diagnostics.Select(d => d.Location.GetLineSpan().StartLinePosition.Line).Should().BeEquivalentTo([25, 26]);
    }
}
