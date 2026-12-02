using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Humans.Analyzers;

/// <summary>
/// HUM0047 — a view writes a number or date straight into an HTML attribute, where it formats with the member's
/// culture: <c>value="@price"</c> renders <c>60,5</c> for a Spanish member, which a <c>type="number"</c> input
/// shows empty and a form posts back as the wrong number (peterdrier/Humans#2581).
/// </summary>
/// <remarks>
/// Views are Razor-generated code, so this analyzer opts in to generated code and reports only generated code that
/// maps back to a .cshtml line. Format the value explicitly: <c>CultureInfo.InvariantCulture</c> for values a
/// browser or script reads, a <c>DateFormattingExtensions</c> or currency helper for text people read.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CultureFormattedAttributeAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "HUM0047";

    private static readonly ImmutableHashSet<string> AttributeWriteMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal, "WriteAttributeValue", "AddHtmlAttributeValue");

    private static readonly ImmutableHashSet<string> CultureFormattedTypes = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "System.Decimal", "System.Double", "System.Single",
        "System.DateTime", "System.DateTimeOffset", "System.DateOnly", "System.TimeOnly",
        "NodaTime.Instant", "NodaTime.LocalDate", "NodaTime.LocalTime", "NodaTime.LocalDateTime",
        "NodaTime.ZonedDateTime", "NodaTime.OffsetDateTime");

    public static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Number or date written into an HTML attribute in the member's culture",
        messageFormat: "A view writes a {0} into an HTML attribute, so it formats in the member's culture (60,5 in Spanish): " +
                       "format it explicitly, with CultureInfo.InvariantCulture for values a browser or script reads, " +
                       "or a date or currency helper for text people read",
        category: AnalyzerCategories.Architecture,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description:
            "CurrentCulture follows the member, so a decimal, double or date written into an attribute renders with " +
            "a comma or a local date order. Inputs, data-* attributes and URLs need the invariant form.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(
            GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(AnalyzeInvocation, OperationKind.Invocation);
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (!context.IsGeneratedCode || !AttributeWriteMethods.Contains(invocation.TargetMethod.Name))
            return;

        foreach (var argument in invocation.Arguments)
        {
            if (argument.Parameter is not { Name: "value" })
                continue;

            var value = argument.Value is IConversionOperation conversion ? conversion.Operand : argument.Value;
            if (value is IInterpolatedStringOperation interpolated)
            {
                foreach (var part in interpolated.Parts.OfType<IInterpolationOperation>())
                    Report(context, part.Expression);
            }
            else
            {
                Report(context, value);
            }
        }
    }

    private static void Report(OperationAnalysisContext context, IOperation value)
    {
        var type = value.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : value.Type;
        var location = value.Syntax.GetLocation();
        if (type is null
            || !CultureFormattedTypes.Contains($"{type.ContainingNamespace?.ToDisplayString()}.{type.MetadataName}")
            || !location.GetMappedLineSpan().HasMappedPath)
            return;

        context.ReportDiagnostic(Diagnostic.Create(Rule, location, type.Name));
    }
}
