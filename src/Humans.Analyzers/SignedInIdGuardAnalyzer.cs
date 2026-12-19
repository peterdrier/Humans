using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Humans.Analyzers;

/// <summary>
/// HUM0074 — in a <c>HumansControllerBase</c> controller, <c>if (GetCurrentUserId() is not { } id)</c> answers
/// <c>Challenge()</c>, never <c>NotFound()</c>, <c>Unauthorized()</c> or <c>Forbid()</c>.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SignedInIdGuardAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "HUM0074";

    private const string ControllerBase = "Humans.Base.Controllers.HumansControllerBase";

    private static readonly ImmutableHashSet<string> WrongAnswers =
        ImmutableHashSet.Create(StringComparer.Ordinal, "NotFound", "Unauthorized", "Forbid");

    public static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Missing signed-in id answered with something other than Challenge()",
        messageFormat: "A missing signed-in id answers Challenge(), not {0}()",
        category: AnalyzerCategories.Architecture,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description:
            "Behind [Authorize] the signed-in id is never missing, so the guard's answer is never seen; one fixed " +
            "answer keeps every author from choosing another. Challenge() is the one that means \"sign in\".");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeIf, SyntaxKind.IfStatement);
    }

    private static void AnalyzeIf(SyntaxNodeAnalysisContext context)
    {
        var ifStatement = (IfStatementSyntax)context.Node;
        if (ifStatement.Condition is not IsPatternExpressionSyntax
            {
                Expression: InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "GetCurrentUserId" } },
                Pattern: UnaryPatternSyntax { Pattern: RecursivePatternSyntax },
            })
            return;

        var returned = ifStatement.Statement switch
        {
            ReturnStatementSyntax r => r.Expression,
            BlockSyntax { Statements.Count: 1 } block when block.Statements[0] is ReturnStatementSyntax r => r.Expression,
            _ => null,
        };
        if (returned is TupleExpressionSyntax tuple)
            returned = tuple.Arguments[0].Expression;
        if (returned is not InvocationExpressionSyntax { Expression: IdentifierNameSyntax answer, ArgumentList.Arguments.Count: 0 }
            || !WrongAnswers.Contains(answer.Identifier.ValueText)
            || !DerivesFromControllerBase(context.ContainingSymbol?.ContainingType))
            return;

        context.ReportDiagnostic(Diagnostic.Create(Rule, answer.GetLocation(), answer.Identifier.ValueText));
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
