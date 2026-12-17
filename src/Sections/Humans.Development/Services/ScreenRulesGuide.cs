using System.Reflection;
using Microsoft.AspNetCore.Razor.Hosting;

namespace Humans.Development.Services;

/// <summary>
/// What /Development/ScreenRules shows for each <c>look</c> rule: a do and a don't, or a reason it shows none.
/// An example is a view at <c>Views/ScreenRules/Examples/_R&lt;n&gt;.cshtml</c>; adding the file is all it takes.
/// </summary>
internal static class ScreenRulesGuide
{
    public const string ExamplesFolder = "/Views/ScreenRules/Examples/";

    /// <summary>Resource keys explaining look rules that a do and a don't cannot honestly show.</summary>
    public static readonly IReadOnlyDictionary<string, string> NotShown = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["R5"] = "Development_NotShown_ReadingWidth",
        ["R58"] = "Development_NotShown_PhoneCards",
    };

    private static readonly Lazy<IReadOnlySet<string>> CompiledExamples = new(FindExamples);

    /// <summary>Rule numbers that have an example view compiled into this assembly.</summary>
    public static IReadOnlySet<string> Examples => CompiledExamples.Value;

    public static string ExamplePath(string number) => $"~{ExamplesFolder}_{number}.cshtml";

    private static HashSet<string> FindExamples() =>
        typeof(ScreenRulesGuide).Assembly.GetCustomAttributes<RazorCompiledItemAttribute>()
            .Select(static item => item.Identifier)
            .Where(static path => path.StartsWith(ExamplesFolder + "_R", StringComparison.Ordinal)
                                  && path.EndsWith(".cshtml", StringComparison.Ordinal))
            .Select(static path => path[(ExamplesFolder.Length + 1)..^".cshtml".Length])
            .ToHashSet(StringComparer.Ordinal);
}
