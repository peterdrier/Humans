using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Humans.Analyzers;

/// <summary>
/// HUM0057 — enums are stored as their member names, so <c>&lt;</c>, <c>&gt;</c>, <c>&lt;=</c> or <c>&gt;=</c> on an
/// enum inside a query compares strings in SQL, not member order. Compare against an explicit list of allowed values.
/// </summary>
/// <remarks>Fires only inside a lambda converted to <c>System.Linq.Expressions.Expression&lt;T&gt;</c>.</remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class EnumOrderingInQueryAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "HUM0057";

    public static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Ordering comparison on an enum inside a query",
        messageFormat: "'{0}' compares the enum {1} inside an expression tree; enums are stored as strings, so SQL compares names, not order. Use allowed.Contains(value).",
        category: AnalyzerCategories.Architecture,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description:
            "Every enum column is stored as its member name (HasConversion<string>), so an ordering operator in a " +
            "LINQ-to-EF query becomes a lexicographic string comparison that disagrees with the enum's numeric order.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(AnalyzeBinary, OperationKind.Binary);
    }

    private static void AnalyzeBinary(OperationAnalysisContext context)
    {
        var op = (IBinaryOperation)context.Operation;
        if (op.OperatorKind is not (BinaryOperatorKind.LessThan or BinaryOperatorKind.LessThanOrEqual
                or BinaryOperatorKind.GreaterThan or BinaryOperatorKind.GreaterThanOrEqual))
            return;

        var enumType = EnumOf(op.LeftOperand) ?? EnumOf(op.RightOperand);
        if (enumType is null || !InExpressionTree(op))
            return;

        context.ReportDiagnostic(Diagnostic.Create(Rule, op.Syntax.GetLocation(), op.Syntax.ToString(), enumType.Name));
    }

    private static ITypeSymbol? EnumOf(IOperation operand)
    {
        var value = operand is IConversionOperation conversion ? conversion.Operand : operand;
        var type = value.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : value.Type;
        return type?.TypeKind == TypeKind.Enum ? type : null;
    }

    private static bool InExpressionTree(IOperation op)
    {
        var model = op.SemanticModel;
        if (model is null)
            return false;

        foreach (var lambda in op.Syntax.AncestorsAndSelf().OfType<LambdaExpressionSyntax>())
        {
            if (model.GetTypeInfo(lambda).ConvertedType is INamedTypeSymbol { IsGenericType: true } converted
                && string.Equals(
                    converted.OriginalDefinition.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                    "global::System.Linq.Expressions.Expression<TDelegate>",
                    StringComparison.Ordinal))
                return true;
        }
        return false;
    }
}
