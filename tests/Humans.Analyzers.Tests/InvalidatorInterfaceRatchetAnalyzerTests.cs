using AwesomeAssertions;
using Microsoft.CodeAnalysis;

namespace Humans.Analyzers.Tests;

public class InvalidatorInterfaceRatchetAnalyzerTests
{
    private const string Stubs = """
                                 namespace Humans.Base.Interfaces
                                 {
                                     public interface IInvalidator { }
                                 }
                                 """;

    private static bool IsHum0028(Diagnostic d) => string.Equals(d.Id, InvalidatorInterfaceRatchetAnalyzer.DiagnosticId, StringComparison.Ordinal);

    [HumansFact]
    public async Task Analyze_NewInvalidatorInterface_Fires()
    {
        var source = Stubs + """

                             namespace Humans.Base.Interfaces.Demo
                             {
                                 public interface INewSomethingInvalidator : Humans.Base.Interfaces.IInvalidator
                                 {
                                     void Invalidate();
                                 }
                             }
                             """;

        var diagnostics = await AnalyzerTestHarness.RunAsync(
            new InvalidatorInterfaceRatchetAnalyzer(),
            "Humans.Application",
            source);

        var hits = diagnostics.Where(IsHum0028).ToList();
        hits.Should().ContainSingle();
        hits[0].Severity.Should().Be(DiagnosticSeverity.Error);
    }

    [HumansFact]
    public async Task Analyze_MarkerItself_IsSilent()
    {
        // The marker only declares itself; the analyzer must not double-flag it.
        var diagnostics = await AnalyzerTestHarness.RunAsync(
            new InvalidatorInterfaceRatchetAnalyzer(),
            "Humans.Application",
            Stubs);

        diagnostics.Where(IsHum0028).Should().BeEmpty();
    }

    [HumansFact]
    public async Task Analyze_UnrelatedInterface_IsSilent()
    {
        var source = Stubs + """

                             namespace Humans.Base.Interfaces.Demo
                             {
                                 public interface IPlainService
                                 {
                                     void Do();
                                 }
                             }
                             """;

        var diagnostics = await AnalyzerTestHarness.RunAsync(
            new InvalidatorInterfaceRatchetAnalyzer(),
            "Humans.Application",
            source);

        diagnostics.Where(IsHum0028).Should().BeEmpty();
    }
}
