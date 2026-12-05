using System.Collections.Immutable;
using Humans.Analyzers.Internal;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Humans.Analyzers;

/// <summary>
/// HUM0028 — every interface that extends <c>Humans.Base.Interfaces.IInvalidator</c> is a new cache-invalidator
/// concept, usually a cross-section write or flush the owning service and its decorator should absorb. Every such interface is an Error.
/// Fires at the declaration, not at consumers.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class InvalidatorInterfaceRatchetAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "HUM0028";

    private const string InvalidatorMarkerFullName = "Humans.Base.Interfaces.IInvalidator";

    private static readonly LocalizableString Title =
        "Cache-invalidator interface count is ratcheted";

    private static readonly LocalizableString MessageFormat =
        "'{0}' extends IInvalidator — a cross-section write or flush belongs in the owning section's service and caching decorator";

    public static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: Title,
        messageFormat: MessageFormat,
        category: AnalyzerCategories.Architecture,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description:
            "A standalone *Invalidator existing is itself the smell — same doctrine as " +
            "crosscut-purity: the count must ratchet down. The IInvalidator marker makes " +
            "the family countable. Interfaces extending IInvalidator are an Error.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(OnCompilationStart);
    }

    private static void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        var invalidatorMarker = context.Compilation.GetTypeByMetadataName(InvalidatorMarkerFullName);
        if (invalidatorMarker is null)
            return;

        context.RegisterSymbolAction(
            ctx => AnalyzeNamedType(ctx, invalidatorMarker),
            SymbolKind.NamedType);
    }

    private static void AnalyzeNamedType(
        SymbolAnalysisContext context,
        INamedTypeSymbol invalidatorMarker)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.TypeKind != TypeKind.Interface)
            return;

        // Don't flag the marker itself.
        if (SymbolEqualityComparer.Default.Equals(type, invalidatorMarker))
            return;

        // Fire only on interfaces that directly declare IInvalidator in their
        // base list — extending an already-flagged grandparent shouldn't
        // double-report. Direct base interfaces only.
        var declaresMarker = false;
        foreach (var iface in type.Interfaces)
        {
            if (SymbolEqualityComparer.Default.Equals(iface, invalidatorMarker))
            {
                declaresMarker = true;
                break;
            }
        }

        if (!declaresMarker)
            return;

        var location = type.Locations.Length > 0 ? type.Locations[0] : Location.None;

        context.ReportDiagnostic(Diagnostic.Create(
            descriptor: Rule,
            location: location,
            effectiveSeverity: DiagnosticSeverity.Error,
            additionalLocations: null,
            properties: null,
            messageArgs: type.Name));
    }
}
