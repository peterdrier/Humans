using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Humans.Analyzers;

/// <summary>
/// HUM0072 — the PRG banner messages are set through <c>HumansControllerBase.SetSuccess</c>, <c>SetError</c> and
/// <c>SetInfo</c>, never by writing their <c>TempData</c> keys directly.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class TempDataMessageAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "HUM0072";

    private const string ControllerBase = "Humans.Base.Controllers.HumansControllerBase";

    private static readonly ImmutableDictionary<string, string> Helpers = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["SuccessMessage"] = "SetSuccess",
        ["ErrorMessage"] = "SetError",
        ["InfoMessage"] = "SetInfo",
    }.ToImmutableDictionary(StringComparer.Ordinal);

    public static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "TempData message written directly",
        messageFormat: "Write the {0} banner with {1}(...) from HumansControllerBase, not TempData[\"{0}\"]",
        category: AnalyzerCategories.Architecture,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description:
            "HumansControllerBase owns the TempData keys behind the success, error and info banners. Writing a key " +
            "directly bypasses the one place they are set.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(AnalyzeAssignment, OperationKind.SimpleAssignment);
    }

    private static void AnalyzeAssignment(OperationAnalysisContext context)
    {
        var assignment = (ISimpleAssignmentOperation)context.Operation;
        if (assignment.Target is not IPropertyReferenceOperation { Property.IsIndexer: true, Arguments.Length: 1 } indexer
            || indexer.Instance is not IPropertyReferenceOperation { Property.Name: "TempData" }
            || indexer.Arguments[0].Value.ConstantValue is not { HasValue: true, Value: string key }
            || !Helpers.TryGetValue(key, out var helper)
            || string.Equals(context.ContainingSymbol.ContainingType?.ToDisplayString(), ControllerBase, StringComparison.Ordinal))
            return;

        context.ReportDiagnostic(Diagnostic.Create(Rule, indexer.Syntax.GetLocation(), key, helper));
    }
}
