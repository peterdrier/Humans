using AwesomeAssertions;

namespace Humans.Analyzers.Tests;

public class BootstrapIconAnalyzerTests
{
    private static Task<System.Collections.Immutable.ImmutableArray<Microsoft.CodeAnalysis.Diagnostic>> RunAsync(string path, string text) =>
        AnalyzerTestHarness.RunAsync(new BootstrapIconAnalyzer(), "Humans.Shifts", "class C { }", additionalFile: (path, text));

    [HumansFact]
    public async Task Analyze_ViewUsesBootstrapIcon_FiresOnViewLine()
    {
        var view = """
            <h1>Shifts</h1>
            <i class="fa-solid fa-gear"></i>
            <i class="bi bi-chevron-right"></i>
            """;

        var diagnostics = await RunAsync("/src/Sections/Humans.Shifts/Views/Index.cshtml", view);

        var diagnostic = diagnostics.Should().ContainSingle().Subject;
        diagnostic.Id.Should().Be(BootstrapIconAnalyzer.DiagnosticId);
        diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Should().Contain("'bi bi-chevron-right'");
        diagnostic.Location.GetLineSpan().StartLinePosition.Line.Should().Be(2);
    }

    [HumansFact]
    public async Task Analyze_NonViewFile_Ignored()
    {
        var diagnostics = await RunAsync("/src/Humans.Web/NameBaseline.txt", "bi bi-gear");

        diagnostics.Should().BeEmpty();
    }
}
