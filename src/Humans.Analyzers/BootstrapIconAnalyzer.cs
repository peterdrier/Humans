using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Humans.Analyzers;

/// <summary>
/// HUM0055 — the app loads Font Awesome 6 only, so a Bootstrap Icons class (<c>bi bi-*</c>) renders nothing.
/// </summary>
/// <remarks>
/// Reads the view text itself: the Razor SDK hands every <c>.cshtml</c> to the compilation as an additional
/// file, and markup literals in the generated code carry no line mapping back to the view.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class BootstrapIconAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "HUM0055";

    private static readonly Regex BootstrapIcon = new(@"\bbi bi-[a-z0-9-]+", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Bootstrap Icons class in a view",
        messageFormat: "'{0}' is a Bootstrap Icons class, which the app does not load: use Font Awesome 6 (fa-solid fa-*)",
        category: AnalyzerCategories.Architecture,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Only Font Awesome 6 is loaded; a bi bi-* icon renders as nothing, with no error anywhere.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterAdditionalFileAction(AnalyzeView);
    }

    private static void AnalyzeView(AdditionalFileAnalysisContext context)
    {
        var file = context.AdditionalFile;
        if (!file.Path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase)
            || file.GetText(context.CancellationToken) is not { } text)
            return;

        foreach (Match match in BootstrapIcon.Matches(text.ToString()))
        {
            var span = new TextSpan(match.Index, match.Length);
            var location = Location.Create(file.Path, span, text.Lines.GetLinePositionSpan(span));
            context.ReportDiagnostic(Diagnostic.Create(Rule, location, match.Value));
        }
    }
}
