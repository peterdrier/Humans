using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Humans.Analyzers;

/// <summary>
/// HUM0075 — a declared permission key is <c>&lt;Noun&gt;.&lt;Verb&gt;</c> and its verb is one of <c>View</c>,
/// <c>Manage</c> and <c>Admin</c>, so every key sits on the one verb ladder the permission engine applies.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class PermissionKeyVerbAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "HUM0075";

    private const string PermissionType = "Humans.Permissions.Contracts.Permission";

    private static readonly ImmutableHashSet<string> Verbs =
        ImmutableHashSet.Create(System.StringComparer.Ordinal, "View", "Manage", "Admin");

    public static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Permission key is not <Noun>.<Verb> with a ladder verb",
        messageFormat: "Permission key '{0}' must be <Noun>.<Verb> with the verb View, Manage or Admin",
        category: AnalyzerCategories.Architecture,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description:
            "Permission keys share three verbs so they read as one grid and the engine can apply the ladder " +
            "(Manage includes View on the same noun). A key with its own verb would sit outside both.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(AnalyzeCreation, OperationKind.ObjectCreation);
    }

    private static void AnalyzeCreation(OperationAnalysisContext context)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        if (!string.Equals(creation.Type?.ToDisplayString(), PermissionType, System.StringComparison.Ordinal))
            return;

        var key = creation.Arguments.FirstOrDefault(a => string.Equals(a.Parameter?.Name, "Key", System.StringComparison.Ordinal));
        if (key?.Value.ConstantValue is not { HasValue: true, Value: string value } || IsOnTheLadder(value))
            return;

        context.ReportDiagnostic(Diagnostic.Create(Rule, key.Syntax.GetLocation(), value));
    }

    private static bool IsOnTheLadder(string key)
    {
        var parts = key.Split('.');
        return parts.Length == 2
            && parts[0].Length > 0
            && char.IsUpper(parts[0][0])
            && parts[0].All(char.IsLetterOrDigit)
            && Verbs.Contains(parts[1]);
    }
}
