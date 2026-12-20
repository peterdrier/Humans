using Microsoft.CodeAnalysis;

namespace Humans.Analyzers.Internal;

/// <summary>Descriptors for the screen-rule checks: a warning each, named after its rule in <c>docs/design/screen-rules.md</c>.</summary>
internal static class ScreenRule
{
    public static DiagnosticDescriptor Create(string id, string rule, string title, string message) => new(
        id: id,
        title: $"{title} (screen rule {rule})",
        messageFormat: $"Screen rule {rule}: {message}",
        category: AnalyzerCategories.ScreenRules,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: $"docs/design/screen-rules.md, {rule}.");
}
