using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Humans.Analyzers;

/// <summary>
/// HUM0074 — in a <c>HumansControllerBase</c> controller, the nullable <c>GetCurrentUserId()</c> is for
/// <c>[AllowAnonymous]</c> actions. Behind <c>[Authorize]</c> the id is never missing: read <c>CurrentUserId</c>.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SignedInIdGuardAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "HUM0074";

    private const string ControllerBase = "Humans.Base.Controllers.HumansControllerBase";

    public static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Nullable signed-in id read behind [Authorize]",
        messageFormat: "Behind [Authorize] the signed-in id is never missing: read CurrentUserId. GetCurrentUserId() is for [AllowAnonymous] actions.",
        category: AnalyzerCategories.Architecture,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description:
            "A nullable id makes every action guard a case that cannot happen, and every author pick their own " +
            "answer for it. CurrentUserId has no null case to answer.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeInvocation, SyntaxKind.InvocationExpression);
    }

    private static void AnalyzeInvocation(SyntaxNodeAnalysisContext context)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;
        var name = invocation.Expression switch
        {
            IdentifierNameSyntax direct => direct,
            MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax or BaseExpressionSyntax, Name: IdentifierNameSyntax qualified } => qualified,
            _ => null,
        };
        if (name is null
            || !string.Equals(name.Identifier.ValueText, "GetCurrentUserId", StringComparison.Ordinal)
            || invocation.ArgumentList.Arguments.Count != 0)
            return;

        var member = context.ContainingSymbol;
        while (member is IMethodSymbol { MethodKind: MethodKind.LocalFunction or MethodKind.AnonymousFunction })
            member = member.ContainingSymbol;

        var type = member?.ContainingType;
        if (!DerivesFromControllerBase(type) || AllowsAnonymous(member))
            return;
        for (var t = type; t is not null; t = t.BaseType)
        {
            if (AllowsAnonymous(t))
                return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Rule, name.GetLocation()));
    }

    private static bool AllowsAnonymous(ISymbol? symbol)
    {
        if (symbol is null)
            return false;

        foreach (var attribute in symbol.GetAttributes())
        {
            if (string.Equals(attribute.AttributeClass?.Name, "AllowAnonymousAttribute", StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static bool DerivesFromControllerBase(INamedTypeSymbol? type)
    {
        for (var t = type?.BaseType; t is not null; t = t.BaseType)
        {
            if (string.Equals(t.ToDisplayString(), ControllerBase, StringComparison.Ordinal))
                return true;
        }

        return false;
    }
}
