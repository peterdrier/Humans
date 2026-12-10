using AwesomeAssertions;
using Humans.Guide.Services;

namespace Humans.Guide.Tests;

public class GuideArchitectureTests
{
    [HumansFact]
    public void GuideFiles_MatchRegisteredStems()
    {
        // GuideFiles is the whole routing and fetch surface: a page added to docs/guide
        // without an entry 404s in-app, and an entry with no file fails its GitHub fetch on
        // every refresh. Neither shows up until someone visits the page.
        var onDisk = Directory
            .GetFiles(Path.Combine(LocateRepoRoot(), "docs", "guide"), "*.md")
            .Select(Path.GetFileNameWithoutExtension)
            .ToHashSet(StringComparer.Ordinal);

        GuideFiles.All.Should().BeEquivalentTo(onDisk);
    }

    [HumansFact]
    public void RoleHeadings_ResolveToPrivilege()
    {
        // An unmapped parenthetical is silent: the segment carries no privilege and reaches
        // nobody it was written for.
        var unmapped = new List<string>();

        foreach (var file in Directory.GetFiles(Path.Combine(LocateRepoRoot(), "docs", "guide"), "*.md"))
        {
            foreach (var raw in File.ReadLines(file))
            {
                var line = raw.TrimEnd('\r');
                var match = GuideSegmenter.RoleHeading.Match(line);
                if (!match.Success || !match.Groups["paren"].Success)
                {
                    continue;
                }

                // "## As a [Coordinator](Glossary.md#coordinator)" — the only parens are a
                // markdown link destination, so the heading carries no role scope.
                var open = match.Groups["paren"].Index - 1;
                if (open >= 1 && line[open - 1] == ']')
                {
                    continue;
                }

                foreach (var token in match.Groups["paren"].Value
                             .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!GuideTestRoles.Map.TryResolve(token, out _))
                    {
                        unmapped.Add($"{Path.GetFileName(file)}: ({token})");
                    }
                }
            }
        }

        unmapped.Should().BeEmpty(
            because: "every guide heading parenthetical must name a key in GuideRolePrivilegeMap");
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Humans.slnx")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? throw new InvalidOperationException(
            "Could not locate repository root (no Humans.slnx above " + AppContext.BaseDirectory + ").");
    }
}
