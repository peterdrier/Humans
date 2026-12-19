using System.Reflection;

namespace Humans.Web.Extensions;

/// <summary>Reports direct dependencies on inactive sections, including those consumed by the Shell.</summary>
internal static class SectionActivation
{
    /// <summary>Compiled references to a section or its contracts leaf count as dependencies.</summary>
    internal static IReadOnlyDictionary<string, IReadOnlyList<string>> DependencyGraph(
        IReadOnlyList<Assembly> discovered)
    {
        var names = SectionNames(discovered);

        return discovered.ToDictionary(
            SectionDiscoveryExtensions.SectionName,
            assembly => ConsumedSections(assembly, names),
            StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Shell dependencies are absent from the graph of section-to-section references.</summary>
    internal static IReadOnlyList<string> ShellDependencies(
        IReadOnlyList<Assembly> discovered,
        Assembly shell) =>
        ConsumedSections(shell, SectionNames(discovered));

    /// <summary>Groups active consumers by inactive dependency for the startup log and <c>/Debug/Sections</c>.</summary>
    internal static IReadOnlyDictionary<string, IReadOnlyList<string>> UnmetDependencies(
        IReadOnlyList<Assembly> discovered,
        Assembly shell,
        IReadOnlySet<string> active)
    {
        var graph = DependencyGraph(discovered);

        return active
            .Select(section => (Consumer: section, Consumed: graph[section]))
            .Append((
                Consumer: SectionDiscoveryExtensions.SectionName(shell),
                Consumed: ShellDependencies(discovered, shell)))
            .SelectMany(x => x.Consumed.Where(dependency => !active.Contains(dependency))
                .Select(dependency => (Dependency: dependency, Dependent: x.Consumer)))
            .GroupBy(x => x.Dependency, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<string>)[.. g.Select(x => x.Dependent)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Order(StringComparer.Ordinal)],
                StringComparer.OrdinalIgnoreCase);
    }

    private static HashSet<string> SectionNames(IReadOnlyList<Assembly> discovered) =>
        discovered.Select(SectionDiscoveryExtensions.SectionName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The discovered sections an assembly references, excluding itself.</summary>
    private static IReadOnlyList<string> ConsumedSections(Assembly assembly, HashSet<string> names)
    {
        var self = SectionDiscoveryExtensions.SectionName(assembly);

        return
        [
            .. assembly.GetReferencedAssemblies()
                .Select(reference => reference.Name)
                .OfType<string>()
                .Where(name => name.StartsWith("Humans.", StringComparison.Ordinal))
                .Select(OwningSection)
                .Where(name => names.Contains(name) && !name.Equals(self, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.Ordinal),
        ];
    }

    /// <summary>The section a referenced <c>Humans.*</c> assembly belongs to.</summary>
    private static string OwningSection(string assemblyName)
    {
        var name = assemblyName["Humans.".Length..];
        return name.EndsWith(".Contracts", StringComparison.Ordinal)
            ? name[..^".Contracts".Length]
            : name;
    }
}
