using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Humans.Analyzers;

/// <summary>
/// HUM0048 — dates and times are NodaTime. A field, property, parameter or return type may not be
/// <c>DateTime</c>, <c>DateTimeOffset</c>, <c>DateOnly</c> or <c>TimeOnly</c>.
/// </summary>
/// <remarks>
/// Allowed: locals (a value read from a library and converted on the spot), members that implement or override
/// a library member outside Humans, and an expression-bodied member that converts between NodaTime and the
/// library type, such as <c>public DateTime StartsAtUtc =&gt; StartsAt.ToDateTimeUtc();</c>.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class BclDateTypeAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "HUM0048";

    public static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Dates and times are NodaTime",
        messageFormat: "'{0}' is {1}; store and expose dates as NodaTime (Instant, LocalDate, LocalDateTime, LocalTime) and convert at the library edge",
        category: AnalyzerCategories.Architecture,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description:
            "Fields, properties, parameters and return types use NodaTime. A library that needs a DateTime gets it " +
            "from a local, an implementation of its own interface, or an expression-bodied conversion member.");

    private static readonly ImmutableHashSet<string> BclDateTypes = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "System.DateTime", "System.DateTimeOffset", "System.DateOnly", "System.TimeOnly");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(AnalyzeField, SymbolKind.Field);
        context.RegisterSymbolAction(AnalyzeProperty, SymbolKind.Property);
        context.RegisterSymbolAction(AnalyzeMethod, SymbolKind.Method);
        context.RegisterSyntaxNodeAction(AnalyzeExpressionBodied,
            SyntaxKind.PropertyDeclaration, SyntaxKind.MethodDeclaration);
    }

    private static void AnalyzeField(SymbolAnalysisContext context)
    {
        var field = (IFieldSymbol)context.Symbol;
        if (field.IsImplicitlyDeclared)
            return;
        Report(context.ReportDiagnostic, field, field.Type);
    }

    private static void AnalyzeProperty(SymbolAnalysisContext context)
    {
        var property = (IPropertySymbol)context.Symbol;
        if (property.IsImplicitlyDeclared || IsExpressionBodied(property))
            return;
        CheckProperty(context.ReportDiagnostic, property);
    }

    private static void AnalyzeMethod(SymbolAnalysisContext context)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (method.IsImplicitlyDeclared
            || method.MethodKind is MethodKind.PropertyGet or MethodKind.PropertySet or MethodKind.EventAdd
                or MethodKind.EventRemove or MethodKind.DelegateInvoke
            || IsExpressionBodied(method))
        {
            return;
        }

        CheckMethod(context.ReportDiagnostic, method);
    }

    /// <summary>
    /// An expression-bodied member whose body works with a NodaTime value is a conversion: the one place a
    /// library type is handed out from, or taken into, NodaTime.
    /// </summary>
    private static void AnalyzeExpressionBodied(SyntaxNodeAnalysisContext context)
    {
        var body = context.Node switch
        {
            PropertyDeclarationSyntax p => p.ExpressionBody?.Expression,
            MethodDeclarationSyntax m => m.ExpressionBody?.Expression,
            _ => null,
        };
        if (body is null || UsesNodaTime(body, context.SemanticModel, context.CancellationToken))
            return;

        switch (context.SemanticModel.GetDeclaredSymbol(context.Node, context.CancellationToken))
        {
            case IPropertySymbol property:
                CheckProperty(context.ReportDiagnostic, property);
                break;
            case IMethodSymbol method:
                CheckMethod(context.ReportDiagnostic, method);
                break;
        }
    }

    private static void CheckProperty(Action<Diagnostic> report, IPropertySymbol property)
    {
        if (!IsLibraryMember(property))
            Report(report, property, property.Type);
    }

    private static void CheckMethod(Action<Diagnostic> report, IMethodSymbol method)
    {
        if (IsLibraryMember(method))
            return;

        if (method.MethodKind == MethodKind.Ordinary)
            Report(report, method, method.ReturnType);

        foreach (var parameter in method.Parameters)
        {
            // A positional record parameter is also its property, which is reported once there.
            if (method.MethodKind == MethodKind.Constructor && IsPositionalProperty(parameter))
                continue;
            Report(report, parameter, parameter.Type);
        }
    }

    private static void Report(Action<Diagnostic> report, ISymbol symbol, ITypeSymbol type)
    {
        var bclType = FindBclDateType(type);
        if (bclType is null)
            return;

        var location = symbol.Locations.FirstOrDefault(l => l.IsInSource);
        if (location is null)
            return;

        report(Diagnostic.Create(Rule, location, symbol.Name, bclType));
    }

    private static string? FindBclDateType(ITypeSymbol type)
    {
        if (BclDateTypes.Contains(type.OriginalDefinition.ToDisplayString()))
            return type.Name;

        switch (type)
        {
            case IArrayTypeSymbol array:
                return FindBclDateType(array.ElementType);
            case INamedTypeSymbol named:
                foreach (var argument in named.TypeArguments)
                {
                    if (FindBclDateType(argument) is { } found)
                        return found;
                }
                return null;
            default:
                return null;
        }
    }

    private static bool IsPositionalProperty(IParameterSymbol parameter) =>
        parameter.ContainingType.GetMembers(parameter.Name).OfType<IPropertySymbol>()
            .Any(p => p.Locations.SequenceEqual(parameter.Locations));

    /// <summary>The member exists because a library outside Humans declares it, so its signature is not ours.</summary>
    private static bool IsLibraryMember(ISymbol member)
    {
        ISymbol? overridden = member switch
        {
            IMethodSymbol m => m.OverriddenMethod,
            IPropertySymbol p => p.OverriddenProperty,
            _ => null,
        };
        if (overridden is not null && IsOutsideHumans(overridden))
            return true;

        var type = member.ContainingType;
        if (type is null)
            return false;

        foreach (var iface in type.AllInterfaces)
        {
            if (!IsOutsideHumans(iface))
                continue;
            foreach (var ifaceMember in iface.GetMembers())
            {
                var implementation = type.FindImplementationForInterfaceMember(ifaceMember);
                if (SymbolEqualityComparer.Default.Equals(implementation, member))
                    return true;
            }
        }

        return false;
    }

    private static bool IsOutsideHumans(ISymbol symbol)
    {
        var assembly = symbol.ContainingAssembly?.Name;
        return assembly is not null
            && !assembly.StartsWith("Humans", StringComparison.Ordinal)
            && symbol.Locations.All(l => !l.IsInSource);
    }

    private static bool IsExpressionBodied(ISymbol member) =>
        member.DeclaringSyntaxReferences.Any(r => r.GetSyntax() switch
        {
            PropertyDeclarationSyntax p => p.ExpressionBody is not null,
            MethodDeclarationSyntax m => m.ExpressionBody is not null,
            _ => false,
        });

    private static bool UsesNodaTime(ExpressionSyntax body, SemanticModel model, CancellationToken cancellationToken) =>
        body.DescendantNodesAndSelf().OfType<ExpressionSyntax>().Any(node =>
            string.Equals(
                model.GetTypeInfo(node, cancellationToken).Type?.ContainingNamespace?.ToDisplayString(),
                "NodaTime",
                StringComparison.Ordinal));
}
