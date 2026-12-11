using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Humans.Analyzers;

/// <summary>
/// HUM0056 — a view renders Markdown only through <c>@Html.SanitizedMarkdown(...)</c>, so every page gets the same
/// pipeline and the same sanitizer. Calling Markdig or HtmlSanitizer in a view bypasses both.
/// </summary>
/// <remarks>Views are Razor-generated code; only generated code that maps back to a .cshtml line is reported.</remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ViewMarkdownRenderingAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "HUM0056";

    private const string MarkdigMarkdown = "Markdig.Markdown";
    private const string HtmlSanitizer = "Ganss.Xss.HtmlSanitizer";

    public static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Markdown rendered in a view outside the sanitized path",
        messageFormat: "A view calls {0} directly: render Markdown with @Html.SanitizedMarkdown(...)",
        category: AnalyzerCategories.Architecture,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description:
            "Markdown in a view goes through the shared SanitizedMarkdown helper, which owns the Markdig pipeline and the " +
            "HTML sanitizer. A view rendering it itself can skip sanitizing and drift from every other page.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(
            GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(AnalyzeInvocation, OperationKind.Invocation);
        context.RegisterOperationAction(AnalyzeObjectCreation, OperationKind.ObjectCreation);
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context)
    {
        var method = ((IInvocationOperation)context.Operation).TargetMethod;
        if (string.Equals(method.Name, "ToHtml", StringComparison.Ordinal) && IsType(method.ContainingType, MarkdigMarkdown))
            Report(context, "Markdig.Markdown.ToHtml");
    }

    private static void AnalyzeObjectCreation(OperationAnalysisContext context)
    {
        if (IsType(((IObjectCreationOperation)context.Operation).Type, HtmlSanitizer))
            Report(context, "new HtmlSanitizer()");
    }

    private static bool IsType(ITypeSymbol? type, string fullName) =>
        string.Equals(type?.ToDisplayString(), fullName, StringComparison.Ordinal);

    private static void Report(OperationAnalysisContext context, string call)
    {
        var location = context.Operation.Syntax.GetLocation();
        var mapped = location.GetMappedLineSpan();
        if (!context.IsGeneratedCode
            || !mapped.HasMappedPath
            || !mapped.Path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase))
            return;

        context.ReportDiagnostic(Diagnostic.Create(Rule, location, call));
    }
}
