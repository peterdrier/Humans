using System.Text.RegularExpressions;
using AwesomeAssertions;
using Humans.Guide.Services;

namespace Humans.Guide.Tests.Services;

public class GuideSegmenterTests
{
    private static GuideSegment Scoped(string markdown, string role) =>
        GuideTestRoles.Segmenter.Segment(markdown).Segments.Single(s => string.Equals(s.Role, role, StringComparison.Ordinal));

    [HumansTheory]
    [Xunit.InlineData(1)]
    [Xunit.InlineData(3)]
    public void Segment_IndentedRoleHeading_RemainsRestricted(int spaces)
    {
        var input = $"Public intro.\n\n{new string(' ', spaces)}## As a Board member / Admin\n\nRestricted guidance.";
        Markdig.Markdown.ToHtml(input).Should().Contain("<h2>As a Board member / Admin</h2>");

        var filtered = GuideFilter.Apply(GuideTestRoles.Segmenter.Segment(input), GuideRoleContext.Anonymous);

        filtered.Should().Contain("Public intro.").And.NotContain("Restricted guidance.");
    }

    [HumansTheory]
    [Xunit.InlineData(1)]
    [Xunit.InlineData(3)]
    public void Segment_IndentedPlainHeading_EndsTheRoleBlock(int spaces)
    {
        var input = $"## As a Board member / Admin\n\nRestricted guidance.\n\n{new string(' ', spaces)}## Related\n\nPublic guidance.";
        Markdig.Markdown.ToHtml(input).Should().Contain("<h2>Related</h2>");

        var filtered = GuideFilter.Apply(GuideTestRoles.Segmenter.Segment(input), GuideRoleContext.Anonymous);

        filtered.Should().Contain("Public guidance.").And.NotContain("Restricted guidance.");
    }

    [HumansTheory]
    [Xunit.InlineData('\u00a0')]
    [Xunit.InlineData('\u2003')]
    public void Segment_NonAsciiSpaceAfterHashes_KeepsBlockOpen(char separator)
    {
        var input = $"## As a Board member / Admin\n\nRestricted guidance.\n\n##{separator}Example\n\nRestricted tail.";
        Markdig.Markdown.ToHtml(input).Should().Contain($"<p>##{separator}Example</p>");

        GuideFilter.Apply(GuideTestRoles.Segmenter.Segment(input), GuideRoleContext.Anonymous)
            .Should().BeEmpty();
    }

    [HumansFact]
    public void Segment_EmptyH2_EndsTheRoleBlock()
    {
        const string input = "## As a Board member / Admin\n\nRestricted guidance.\n\n##\n\nPublic guidance.";
        Markdig.Markdown.ToHtml(input).Should().Contain("<h2></h2>");

        GuideFilter.Apply(GuideTestRoles.Segmenter.Segment(input), GuideRoleContext.Anonymous)
            .Should().Contain("Public guidance.").And.NotContain("Restricted guidance.");
    }

    [HumansFact]
    public void Segment_IndentedRoleText_IsUnscopedCode()
    {
        const string input = "    ## As a Board member / Admin\n    Sample text.";
        Markdig.Markdown.ToHtml(input).Should().Contain("<pre><code>");

        GuideFilter.Apply(GuideTestRoles.Segmenter.Segment(input), GuideRoleContext.Anonymous)
            .Should().Be(input);
    }

    [HumansFact]
    public void Segment_VolunteerBlock_CarriesTheVolunteerRole()
    {
        const string input = """
                             # Profiles

                             ## What this section is for

                             Intro.

                             ## As a Volunteer

                             Do volunteer things.

                             ## Related sections
                             """;

        var segment = Scoped(input, GuideDocument.Volunteer);

        segment.Privileges.Should().BeEmpty();
        segment.Markdown.Should().Contain("## As a Volunteer");
        segment.Markdown.Should().Contain("Do volunteer things.");
        segment.Markdown.Should().NotContain("Related sections");
    }

    [HumansFact]
    public void Segment_CoordinatorWithParenthetical_CapturesRoles()
    {
        const string input = """
                             ## As a Coordinator (Consent Admin)

                             Do consent-coordinator things.

                             ## Related sections
                             """;

        Scoped(input, GuideDocument.Coordinator)
            .Privileges.Should().ContainSingle().Which.Should().Be("ConsentAdmin");
    }

    [HumansFact]
    public void Segment_BoardAdminWithParenthetical_CapturesSystemRole()
    {
        const string input = """
                             ## As a Board member / Admin (Camps Admin)

                             Do camp admin things.
                             """;

        Scoped(input, GuideDocument.BoardAdmin)
            .Privileges.Should().ContainSingle().Which.Should().Be("CampsAdmin");
    }

    [HumansFact]
    public void Segment_HeadingWithGlossaryLink_StillMatches()
    {
        const string input = """
                             ## As a [Volunteer](Glossary.md#volunteer)

                             Content.
                             """;

        Scoped(input, GuideDocument.Volunteer).Privileges.Should().BeEmpty();
    }

    [HumansFact]
    public void Segment_EndsBlockAtNextRoleHeading()
    {
        const string input = """
                             ## As a Volunteer

                             Volunteer stuff.

                             ## As a Coordinator

                             Coordinator stuff.
                             """;

        var document = GuideTestRoles.Segmenter.Segment(input);

        document.Segments.Should().HaveCount(2);
        document.Segments[0].Role.Should().Be(GuideDocument.Volunteer);
        document.Segments[0].Markdown.Should().NotContain("Coordinator stuff.");
        document.Segments[1].Role.Should().Be(GuideDocument.Coordinator);
    }

    [HumansFact]
    public void Segment_EndsBlockAtRelatedSectionsHeading()
    {
        const string input = """
                             ## As a Volunteer

                             Content.

                             ## Related sections

                             See other stuff.
                             """;

        var document = GuideTestRoles.Segmenter.Segment(input);

        document.Segments.Should().HaveCount(2);
        document.Segments[0].Role.Should().Be(GuideDocument.Volunteer);
        document.Segments[1].Role.Should().BeNull(because: "a plain ## heading closes the block");
        document.Segments[1].Markdown.Should().Contain("See other stuff.");
    }

    [HumansFact]
    public void Segment_NoAsAHeadings_IsOneUnscopedSegment()
    {
        const string input = """
                             # Glossary

                             ## Admin

                             A human with full access.

                             ## Board

                             The governance body.
                             """;

        var document = GuideTestRoles.Segmenter.Segment(input);

        document.Segments.Should().ContainSingle();
        document.Segments[0].Role.Should().BeNull();
        document.Segments[0].Markdown.Should().Be(input);
    }

    [HumansFact]
    public void Segment_ParentheticalWithUnknownToken_OmitsItButKeepsHeading()
    {
        const string input = """
                             ## As a Board member / Admin (Camps Admin, Mystery Role)

                             Content.
                             """;

        var segment = Scoped(input, GuideDocument.BoardAdmin);

        // Unknown tokens must not become a privilege nobody can hold.
        segment.Privileges.Should().ContainSingle().Which.Should().Be("CampsAdmin");

        // The heading itself is passed through unchanged so that any markdown
        // links inside it (e.g. "[Volunteer](Glossary.md#volunteer)") survive.
        segment.Markdown.Should().Contain("## As a Board member / Admin (Camps Admin, Mystery Role)");
    }

    [HumansFact]
    public void Segment_HeadingWithGlossaryLink_KeepsLink()
    {
        // The heading has a markdown link whose URL is parenthesised,
        // and a trailing role parenthetical. The segmenter must not mangle either — the
        // link's URL must survive so Markdig can render it, and the captured
        // parenthetical must be the trailing role, never the link target.
        const string input = """
                             ## As a [Coordinator](Glossary.md#coordinator) (Camp Lead)

                             Content.
                             """;

        var segment = Scoped(input, GuideDocument.Coordinator);

        segment.Markdown.Should().Contain("[Coordinator](Glossary.md#coordinator)");
        segment.Markdown.Should().Contain("(Camp Lead)");
        segment.Privileges.Should().Contain(GuideRolePrivilegeMap.CampLead);
    }

    [HumansFact]
    public void Segment_ShippedCampsLeadHeading_CarriesTheCampLeadToken()
    {
        // End-to-end on the real file: its camp-lead heading must resolve to a privilege.
        var markdown = File.ReadAllText(
            Path.Combine(LocateRepoRoot(), "docs", "guide", "Camps.md"));

        GuideTestRoles.Segmenter.Segment(markdown).Segments
            .Where(s => string.Equals(s.Role, GuideDocument.Coordinator, StringComparison.Ordinal))
            .SelectMany(s => s.Privileges)
            .Should().Contain(GuideRolePrivilegeMap.CampLead);
    }

    [HumansFact]
    public void Segment_ShippedRoleHeadings_OpenScopedSegments()
    {
        var guideDir = Path.Combine(LocateRepoRoot(), "docs", "guide");
        var unscoped = new List<string>();

        foreach (var file in Directory.GetFiles(guideDir, "*.md"))
        {
            var document = GuideTestRoles.Segmenter.Segment(File.ReadAllText(file));

            foreach (var heading in RoleHeadings(File.ReadAllText(file)))
            {
                var owner = document.Segments.FirstOrDefault(s => s.Markdown.Contains(heading, StringComparison.Ordinal));
                if (owner is null || owner.Role is null)
                {
                    unscoped.Add($"{Path.GetFileName(file)}: {heading}");
                }
            }
        }

        unscoped.Should().BeEmpty(
            "an 'As a …' heading the segmenter leaves unscoped is served to every visitor, "
            + "anonymous included — GuideFilter can only drop segments that carry a role");
    }

    [HumansTheory]
    [Xunit.InlineData("<!--", "-->", "Example")]
    [Xunit.InlineData("<!--", "-->", "As a Volunteer")]
    [Xunit.InlineData("<pre>", "</pre>", "Example")]
    [Xunit.InlineData("<pre>", "</pre>", "As a Volunteer")]
    public void Segment_HeadingInHtmlBlock_KeepsTailRestricted(string open, string close, string sample)
    {
        var input = $"## As a Board member / Admin\n\nRestricted intro.\n\n{open}\n## {sample}\n{close}\n\nRestricted tail.\n\n## Related\n\nPublic tail.";
        Markdig.Markdown.ToHtml(input).Should().NotContain($"<h2>{sample}</h2>").And.Contain("<h2>Related</h2>");

        var document = GuideTestRoles.Segmenter.Segment(input);
        var filtered = GuideFilter.Apply(document, GuideRoleContext.Anonymous);

        filtered.Should().Contain("Public tail.").And.NotContain("Restricted intro.").And.NotContain("Restricted tail.");
        document.Segments.Should().HaveCount(2);
        document.Segments[0].Markdown.Should().Contain($"{open}\n## {sample}\n{close}");
    }

    [HumansFact]
    public void Segment_FencedH2InRoleBlock_KeepsBlockOpen()
    {
        // An untracked "## …" inside a fence must not close the Board/Admin block, or everything
        // after it goes out unscoped — to anonymous readers included.
        const string input = """
                             ## As a Board member / Admin (Teams Admin)

                             Board-only guidance.

                             ```markdown
                             ## Example
                             ```

                             Still board-only guidance.
                             """;

        var document = GuideTestRoles.Segmenter.Segment(input);

        document.Segments.Should().ContainSingle();
        document.Segments[0].Role.Should().Be(GuideDocument.BoardAdmin);

        GuideFilter.Apply(document, GuideRoleContext.Anonymous)
            .Should().BeEmpty("every line of the file belongs to a block anonymous cannot see");
    }

    [HumansFact]
    public void Segment_FencedRoleHeading_DoesNotOpenABlock()
    {
        // The other half: a role heading quoted inside a fence is documentation about the
        // grammar, not an instance of it. Opening a block there would scope prose that follows
        // it to a role nobody wrote it for.
        const string input = """
                             # Writing guide pages

                             Scope a section to a role by opening it with a heading like this:

                             ```markdown
                             ## As a Coordinator (Consent Admin)
                             ```

                             The parenthetical must name a mapped privilege.
                             """;

        var document = GuideTestRoles.Segmenter.Segment(input);

        document.Segments.Should().ContainSingle();
        document.Segments[0].Role.Should().BeNull();
        document.Segments[0].Markdown.Should().Be(input);
    }

    [HumansFact]
    public void Segment_TildeFence_IsTrackedToo()
    {
        const string input = """
                             ## As a Coordinator

                             Coordinator-only guidance.

                             ~~~
                             ## Example
                             ~~~

                             Still coordinator-only guidance.
                             """;

        var document = GuideTestRoles.Segmenter.Segment(input);

        document.Segments.Should().ContainSingle();
        document.Segments[0].Role.Should().Be(GuideDocument.Coordinator);
    }

    [HumansFact]
    public void Segment_FenceClosedByALongerRun_ResumesHeadingTracking()
    {
        // Fence bookkeeping must actually reopen, or everything after the first fence in a file
        // becomes one unscoped segment and the role model quietly stops applying.
        const string input = """
                             ## As a Volunteer

                             Volunteer guidance.

                             ```
                             ## Not a heading
                             ````

                             ## Related sections

                             Everyone sees this.
                             """;

        var document = GuideTestRoles.Segmenter.Segment(input);

        document.Segments.Should().HaveCount(2);
        document.Segments[0].Role.Should().Be(GuideDocument.Volunteer);
        document.Segments[0].Markdown.Should().NotContain("Everyone sees this.");
        document.Segments[1].Role.Should().BeNull();
    }

    [HumansFact]
    public void Segment_BacktickInBacktickInfoString_IsNotFence()
    {
        // CommonMark forbids a
        // backtick inside a backtick fence's info string, so this line opens no block and the
        // heading below it is a real heading. A segmenter that entered fence state here would
        // swallow that heading and serve the Board/Admin block to everyone.
        const string input = """
                             # Page

                             ```md`x

                             ## As a Board member / Admin (Teams Admin)

                             Board-only guidance.
                             """;

        var document = GuideTestRoles.Segmenter.Segment(input);

        document.Segments.Should().HaveCount(2);
        document.Segments[1].Role.Should().Be(GuideDocument.BoardAdmin);

        GuideFilter.Apply(document, GuideRoleContext.Anonymous)
            .Should().NotContain("Board-only guidance.");
    }

    [HumansFact]
    public void Segment_BacktickInTildeInfoString_IsFence()
    {
        // The backtick restriction is backtick-fences-only; a tilde fence's info string may
        // carry one. Rejecting it here would let a fenced sample heading end a tilde block.
        const string input = """
                             ## As a Coordinator

                             Coordinator-only guidance.

                             ~~~md`x
                             ## Example
                             ~~~

                             Still coordinator-only guidance.
                             """;

        var document = GuideTestRoles.Segmenter.Segment(input);

        document.Segments.Should().ContainSingle();
        document.Segments[0].Role.Should().Be(GuideDocument.Coordinator);
    }

    [HumansFact]
    public void Segment_EveryShippedFile_RejoinsToTheOriginal()
    {
        // The filter selects segments and joins them; if the join is not lossless, a reader who
        // can see everything gets a mangled page. Proven on the whole shipped corpus.
        foreach (var file in Directory.GetFiles(Path.Combine(LocateRepoRoot(), "docs", "guide"), "*.md"))
        {
            var markdown = File.ReadAllText(file);
            var rejoined = string.Join('\n',
                GuideTestRoles.Segmenter.Segment(markdown).Segments.Select(s => s.Markdown));

            rejoined.Should().Be(markdown, because: $"{Path.GetFileName(file)} must survive a round trip");
        }
    }

    private static readonly Regex AnyRoleHeading = new(
        @"^ {0,3}##[ \t]+As\s+an?\s",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(250));

    private static IEnumerable<string> RoleHeadings(string markdown) =>
        markdown.Split('\n')
            .Select(l => l.TrimEnd('\r'))
            .Where(l => AnyRoleHeading.IsMatch(l));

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
