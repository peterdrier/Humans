using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Humans.Analyzers;

/// <summary>
/// HUM0073 — a namespace segment named <c>System</c> below the root shadows the BCL: inside
/// <c>Humans.X.Data.Configurations</c>, <c>System.Linq.Expressions</c> resolves to <c>Humans.X.Data.Configurations.System</c>
/// first and stops compiling in every sibling folder.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SystemNamespaceSegmentAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "HUM0073";

    public static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Namespace segment named System",
        messageFormat: "Namespace '{0}' has a segment named System, which shadows the BCL System namespace for its siblings: rename the folder (SystemSettings, Platform, Infra)",
        category: AnalyzerCategories.Structure,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description:
            "C# resolves a qualified name relative to the enclosing namespaces before the global one, so an inner " +
            "System namespace captures every System.X reference in the namespaces around it.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(
            AnalyzeNamespace, SyntaxKind.NamespaceDeclaration, SyntaxKind.FileScopedNamespaceDeclaration);
    }

    private static void AnalyzeNamespace(SyntaxNodeAnalysisContext context)
    {
        var name = ((BaseNamespaceDeclarationSyntax)context.Node).Name;
        var isNested = context.Node.Parent is BaseNamespaceDeclarationSyntax;
        var segments = name.ToString().Split('.');
        if (!segments.Skip(isNested ? 0 : 1).Any(s => string.Equals(s.Trim(), "System", StringComparison.Ordinal)))
            return;

        context.ReportDiagnostic(Diagnostic.Create(Rule, name.GetLocation(), name.ToString()));
    }
}
