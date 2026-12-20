using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Humans.Analyzers.Internal;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Humans.Analyzers;

/// <summary>
/// The screen rules that need the compiler's types: R47 (a table with no empty message), R72 (the currency format
/// specifier) and R87 (a boolean attribute given a string). Views are read as Razor-generated code; R47 and R87 are
/// reported only where it maps back to a <c>.cshtml</c> line, R72 in other C# too.
/// <c>@* screen-rules: exempt (why) *@</c> skips a view here too.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ScreenRulesCodeAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor TableWithoutEmptyMessage = ScreenRule.Create(
        "HUM0065", "R47", "Table without an empty message",
        "this table has no .Empty(\"...\"): say what belongs there and what to do next, or who can fill it");

    public static readonly DiagnosticDescriptor CurrencyFormat = ScreenRule.Create(
        "HUM0068", "R72", "Money formatted with the currency specifier",
        "\"{0}\" formats money in the server's currency and layout: use ToEuro()");

    public static readonly DiagnosticDescriptor BooleanAttributeString = ScreenRule.Create(
        "HUM0071", "R87", "Boolean attribute given a string",
        "{0}=\"...\" gets a string, and any string turns it on (\"False\" and \"\" too): give it a bool, or a string that is null when off");

    private static readonly Regex CurrencySpecifier = new(@"^[Cc]\d{0,2}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly ImmutableHashSet<string> BooleanAttributes = ImmutableHashSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "disabled", "checked", "selected", "readonly", "required", "multiple", "autofocus", "hidden", "open",
        "novalidate", "formnovalidate", "async", "defer", "autoplay", "controls", "loop", "muted", "inert", "reversed");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        [TableWithoutEmptyMessage, CurrencyFormat, BooleanAttributeString];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(AnalyzeInvocation, OperationKind.Invocation);
        context.RegisterOperationAction(AnalyzeInterpolation, OperationKind.Interpolation);
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        switch (invocation.TargetMethod.Name)
        {
            case "For" when string.Equals(invocation.TargetMethod.ContainingType.ToDisplayString(), "Humans.Base.Models.Tables.TableModel", StringComparison.Ordinal):
                CheckTable(context, invocation);
                break;
            case "ToString" when invocation.Instance is { Type: var instanceType } && IsNumber(instanceType)
                                 && invocation.Arguments.Length > 0
                                 && invocation.Arguments[0].Value.ConstantValue is { HasValue: true, Value: string format }
                                 && CurrencySpecifier.IsMatch(format):
                Report(context, CurrencyFormat, invocation.Arguments[0].Syntax.GetLocation(), format);
                break;
            case "BeginWriteAttribute" or "BeginAddHtmlAttributeValues" when context.IsGeneratedCode:
                CheckBooleanAttribute(context, invocation);
                break;
        }
    }

    private static void AnalyzeInterpolation(OperationAnalysisContext context)
    {
        var interpolation = (IInterpolationOperation)context.Operation;
        if (interpolation.FormatString?.ConstantValue is { HasValue: true, Value: string format }
            && CurrencySpecifier.IsMatch(format)
            && IsNumber(interpolation.Expression.Type))
            Report(context, CurrencyFormat, interpolation.FormatString.Syntax.GetLocation(), format);
    }

    private static bool IsNumber(ITypeSymbol? type) => type?.SpecialType is
        SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single
        or SpecialType.System_Int32 or SpecialType.System_Int64;

    /// <summary>R47: the builder chain, or the local it lands in, never calls <c>.Empty(...)</c>.</summary>
    private static void CheckTable(OperationAnalysisContext context, IInvocationOperation tableFor)
    {
        // Rows written out in the view (a key/value table) can never be empty.
        var rows = Unwrap(tableFor.Arguments[0].Value);
        if (rows is IArrayCreationOperation { Initializer.ElementValues.Length: > 0 }
            or ICollectionExpressionOperation { Elements.Length: > 0 })
            return;

        if (IsGuardedByEmptyCheck(tableFor, rows))
            return;

        IOperation chain = tableFor;
        while (chain.Parent is IInvocationOperation next && next.Instance == chain)
        {
            if (string.Equals(next.TargetMethod.Name, "Empty", StringComparison.Ordinal))
                return;
            chain = next;
        }

        var local = chain.Parent switch
        {
            IVariableInitializerOperation { Parent: IVariableDeclaratorOperation declarator } => declarator.Symbol,
            ISimpleAssignmentOperation { Target: ILocalReferenceOperation target } => target.Local,
            _ => null,
        };
        if (local is not null && CallsEmptyOn(Root(tableFor), local))
            return;

        var location = tableFor.Syntax is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access }
            ? access.Name.GetLocation()
            : tableFor.Syntax.GetLocation();
        Report(context, TableWithoutEmptyMessage, location);
    }

    /// <summary>
    /// <c>@if (rows.Count == 0) { &lt;empty-state&gt; } else { table }</c>: the view already says what the empty case is.
    /// True when an enclosing <c>if</c> asks Count, Any, Length or IsEmpty of something the rows are built from.
    /// </summary>
    private static bool IsGuardedByEmptyCheck(IOperation tableFor, IOperation rows)
    {
        var sources = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (var operation in rows.DescendantsAndSelf())
        {
            // The view's Model is behind every value on the page: naming it ties no condition to these rows.
            if (Referenced(operation) is { Name: not "Model" } symbol)
                sources.Add(symbol);
        }

        for (var parent = tableFor.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is not IConditionalOperation { Condition: var condition })
                continue;

            var asksEmptiness = false;
            var namesRows = false;
            foreach (var operation in condition.DescendantsAndSelf())
            {
                asksEmptiness |= operation switch
                {
                    IPropertyReferenceOperation { Property.Name: "Count" or "Length" or "IsEmpty" } => true,
                    IInvocationOperation { TargetMethod.Name: "Any" or "Count" } => true,
                    _ => false,
                };
                namesRows |= Referenced(operation) is { } symbol && sources.Contains(symbol);
            }

            if (asksEmptiness && namesRows)
                return true;
        }

        return false;
    }

    private static ISymbol? Referenced(IOperation operation) => operation switch
    {
        IPropertyReferenceOperation property => property.Property,
        IFieldReferenceOperation field => field.Field,
        ILocalReferenceOperation local => local.Local,
        IParameterReferenceOperation parameter => parameter.Parameter,
        _ => null,
    };

    private static bool CallsEmptyOn(IOperation root, ILocalSymbol local)
    {
        foreach (var operation in root.Descendants())
        {
            if (operation is not IInvocationOperation { TargetMethod.Name: "Empty" } empty)
                continue;

            var receiver = empty.Instance;
            while (receiver is IInvocationOperation inner)
                receiver = inner.Instance;
            if (receiver is ILocalReferenceOperation reference && SymbolEqualityComparer.Default.Equals(reference.Local, local))
                return true;
        }

        return false;
    }

    /// <summary>
    /// R87: Razor drops a boolean attribute for <c>false</c> or null and writes its name for <c>true</c>, so a bool is
    /// safe. A string is written as it is, and a present attribute is on whatever it says.
    /// </summary>
    private static void CheckBooleanAttribute(OperationAnalysisContext context, IInvocationOperation begin)
    {
        var name = Argument(begin, "name") ?? Argument(begin, "attributeName");
        if (name?.ConstantValue.Value is not string attribute
            || !BooleanAttributes.Contains(attribute)
            || Argument(begin, "attributeValuesCount")?.ConstantValue.Value is not 1
            || begin.Parent is not IExpressionStatementOperation { Parent: IBlockOperation block } statement)
            return;

        var index = block.Operations.IndexOf(statement);
        if (index + 1 >= block.Operations.Length
            || block.Operations[index + 1] is not IExpressionStatementOperation { Operation: IInvocationOperation write }
            || write.TargetMethod.Name is not ("WriteAttributeValue" or "AddHtmlAttributeValue")
            || Argument(write, "value") is not { } value)
            return;

        if (AlwaysPresent(Unwrap(value)))
            Report(context, BooleanAttributeString, Unwrap(value).Syntax.GetLocation(), attribute);
    }

    /// <summary>
    /// A value that renders the attribute either way: a conditional between two strings neither of which is null,
    /// or a bool turned into text.
    /// </summary>
    private static bool AlwaysPresent(IOperation value)
    {
        if (value is IConditionalOperation { WhenFalse: { } whenFalse } conditional)
            return IsConstantString(Unwrap(conditional.WhenTrue)) && IsConstantString(Unwrap(whenFalse));

        while (value is IInvocationOperation { TargetMethod.Name: "ToLower" or "ToLowerInvariant" or "ToUpper" or "ToUpperInvariant", Instance: { } text })
            value = text;

        return value is IInvocationOperation { TargetMethod.Name: "ToString", Instance.Type: { } type }
               && (type.SpecialType == SpecialType.System_Boolean
                   || type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
                   && nullable.TypeArguments[0].SpecialType == SpecialType.System_Boolean);
    }

    private static bool IsConstantString(IOperation operation) => operation.ConstantValue is { HasValue: true, Value: string };

    private static IOperation? Argument(IInvocationOperation invocation, string parameter)
    {
        foreach (var argument in invocation.Arguments)
        {
            if (string.Equals(argument.Parameter?.Name, parameter, StringComparison.Ordinal))
                return argument.Value;
        }

        return null;
    }

    private static IOperation Unwrap(IOperation operation)
    {
        while (operation is IConversionOperation conversion)
            operation = conversion.Operand;
        return operation;
    }

    private static IOperation Root(IOperation operation)
    {
        while (operation.Parent is { } parent)
            operation = parent;
        return operation;
    }

    private static void Report(OperationAnalysisContext context, DiagnosticDescriptor rule, Location location, params object[] args)
    {
        var mapped = location.GetMappedLineSpan();
        var isView = mapped.HasMappedPath && mapped.Path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase);
        if (!isView && (!rule.Equals(CurrencyFormat) || context.IsGeneratedCode))
            return;

        if (isView && IsExemptView(context, mapped.Path))
            return;

        context.ReportDiagnostic(Diagnostic.Create(rule, location, args));
    }

    private static bool IsExemptView(OperationAnalysisContext context, string path)
    {
        var wanted = path.Replace('\\', '/');
        foreach (var file in context.Options.AdditionalFiles)
        {
            if (string.Equals(file.Path.Replace('\\', '/'), wanted, StringComparison.OrdinalIgnoreCase))
                return file.GetText(context.CancellationToken) is { } text && ScreenRulesAnalyzer.IsExempt(text.ToString());
        }

        return false;
    }
}
