using System.Collections.Immutable;
using System.Globalization;
using AwesomeAssertions;
using Microsoft.CodeAnalysis;

namespace Humans.Analyzers.Tests;

public class ScreenRulesAnalyzerTests
{
    private const string ViewPath = "/src/Sections/Humans.Shifts/Views/Shifts/Index.cshtml";

    private static Task<ImmutableArray<Diagnostic>> RunAsync(string text, string path = ViewPath) =>
        AnalyzerTestHarness.RunAsync(new ScreenRulesAnalyzer(), "Humans.Shifts", "class C { }", additionalFile: (path, text));

    private static async Task<List<Diagnostic>> RunAsync(DiagnosticDescriptor rule, string text, string path = ViewPath) =>
        (await RunAsync(text, path)).Where(d => string.Equals(d.Id, rule.Id, StringComparison.Ordinal)).ToList();

    private static int Line(Diagnostic diagnostic) => diagnostic.Location.GetLineSpan().StartLinePosition.Line;

    private static string Message(Diagnostic diagnostic) => diagnostic.GetMessage(CultureInfo.InvariantCulture);

    [HumansFact]
    public async Task Analyze_InlineStyle_FiresAsSuggestion()
    {
        var diagnostics = await RunAsync(ScreenRulesAnalyzer.OneOffStyle, """
            <div class="mb-3">
            <div style="max-width: 720px; margin: 0 auto;">
            """);

        var diagnostic = diagnostics.Should().ContainSingle().Subject;
        diagnostic.Severity.Should().Be(DiagnosticSeverity.Info);
        Line(diagnostic).Should().Be(1);
        Message(diagnostic).Should().StartWith("Screen rule R76: an inline style=");
    }

    [HumansFact]
    public async Task Analyze_CustomPropertyOrDataWidth_Ignored()
    {
        var diagnostics = await RunAsync(ScreenRulesAnalyzer.OneOffStyle, """
            <div class="stats" style="--stats-cols: 3">
            <div class="progress-bar" style="width: @pct%;"></div>
            <div class="progress-bar" style="width: @Math.Min(pct, 100).ToString("0", CultureInfo.InvariantCulture)%"></div>
            """);

        diagnostics.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Analyze_DynamicStyleOrStaticWidth_Fires()
    {
        var diagnostics = await RunAsync(ScreenRulesAnalyzer.OneOffStyle, """
            <div style="display: @(open ? "block" : "none");">
            <div class="progress-bar" style="width: 65%;"></div>
            """);

        diagnostics.Select(Line).Should().Equal(0, 1);
    }

    [HumansFact]
    public async Task Analyze_HandPickedClasses_FireOnEachToken()
    {
        var diagnostics = await RunAsync(ScreenRulesAnalyzer.OneOffStyle, """
            <div class="fs-4 fw-bold">@count</div>
            <i class="fa-solid fa-trash fa-3x"></i>
            <div class="display-4">@total</div>
            <div class="card-header bg-primary text-white">
            <div class="card-header bg-info-subtle">
            """);

        diagnostics.Select(Message).Should().SatisfyRespectively(
            m => m.Should().Contain("(fs-4)"),
            m => m.Should().Contain("(fa-3x)"),
            m => m.Should().Contain("(display-4)"),
            m => m.Should().Contain("(text-white)"),
            m => m.Should().Contain("(bg-info-subtle)"));
    }

    [HumansFact]
    public async Task Analyze_DisplayOnHeadingOrSmallIcon_Ignored()
    {
        var diagnostics = await RunAsync(ScreenRulesAnalyzer.OneOffStyle, """
            <h2 class="display-6">Totals</h2>
            <i class="fa-solid fa-gear fa-lg"></i>
            <span class="d-none fs-something">x</span>
            """);

        diagnostics.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Analyze_HexInViewCss_FiresOnDeclarationsOnly()
    {
        var diagnostics = await RunAsync(ScreenRulesAnalyzer.OneOffStyle, """
            <style>
                .legend { color: #3d2b1f; }
                #fade .x { background: var(--h-bg-card, #fff); }
            </style>
            <p>Settings &#9656; Gate</p>
            <svg><path fill="#FFC107" /></svg>
            <script>const palette = ['#4e79a7'];</script>
            """);

        var diagnostic = diagnostics.Should().ContainSingle().Subject;
        Message(diagnostic).Should().Contain("(#3d2b1f)");
    }

    [HumansFact]
    public async Task Analyze_TonedBadge_Fires()
    {
        var diagnostics = await RunAsync(ScreenRulesAnalyzer.RawBadge, """
            <span class="badge bg-success">Active</span>
            <span class="badge text-bg-warning">Retrying</span>
            <span class="badge @(ok ? "bg-success" : "bg-danger")">@state</span>
            """);

        diagnostics.Select(Line).Should().Equal(0, 1, 2);
    }

    [HumansFact]
    public async Task Analyze_PlainBadgeOrStatusBadge_Ignored()
    {
        var diagnostics = await RunAsync("""
            <span class="badge bg-secondary">@Model.Rows.Count rows</span>
            <span class="badge bg-light text-dark border">@team</span>
            <status-badge value="@Model.Status" class="ms-1" />
            """);

        diagnostics.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Analyze_HandWrittenTable_Fires()
    {
        var diagnostics = await RunAsync(ScreenRulesAnalyzer.HandWrittenTable, """
            <table class="table">
                <thead><tr><th>Period</th><th>Net</th></tr></thead>
                <tbody>@foreach (var row in Model.Rows) { <tr><td>@row.Period</td></tr> }</tbody>
            </table>
            """);

        Line(diagnostics.Should().ContainSingle().Subject).Should().Be(0);
    }

    [HumansFact]
    public async Task Analyze_MatrixOrSharedTablePartial_Ignored()
    {
        var matrix = await RunAsync(ScreenRulesAnalyzer.HandWrittenTable, """
            <table class="table calendar-grid">
                <thead><tr>@foreach (var day in days) { <th>@day</th> }</tr></thead>
            </table>
            """);
        var partial = await RunAsync(ScreenRulesAnalyzer.HandWrittenTable, "<table class=\"table\"></table>", "/src/Humans.Base/Views/Shared/_Table.cshtml");

        matrix.Should().BeEmpty();
        partial.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Analyze_BareH1_FiresUnlessVisuallyHidden()
    {
        var diagnostics = await RunAsync(ScreenRulesAnalyzer.PageTitle, """
            <h1 class="visually-hidden">@ViewData["Title"]</h1>
            <h1 class="h4 mb-3">@Localizer["Title"]</h1>
            <page-header title="A" />
            """);

        Line(diagnostics.Should().ContainSingle().Subject).Should().Be(1);
    }

    [HumansFact]
    public async Task Analyze_HandRolledBreadcrumb_FiresOutsideComponent()
    {
        const string crumbs = """<ol class="breadcrumb"><li class="breadcrumb-item">Home</li></ol>""";

        var view = await RunAsync(ScreenRulesAnalyzer.HandRolledBreadcrumb, crumbs);
        var component = await RunAsync(ScreenRulesAnalyzer.HandRolledBreadcrumb, crumbs, "/src/Humans.Base/Views/Shared/Components/Breadcrumb/Default.cshtml");

        view.Should().ContainSingle();
        component.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Analyze_AsteriskMark_Fires()
    {
        var diagnostics = await RunAsync(ScreenRulesAnalyzer.AsteriskMark, """
            <label for="name" class="form-label">@Localizer["Name"] <span class="text-danger">*</span></label>
            <label for="note" class="form-label">@Localizer["Note"] <span class="text-muted">(optional)</span></label>
            """);

        Line(diagnostics.Should().ContainSingle().Subject).Should().Be(0);
    }

    [HumansFact]
    public async Task Analyze_AlertWithoutRole_Fires()
    {
        var diagnostics = await RunAsync(ScreenRulesAnalyzer.AlertWithoutRole, """
            <div class="alert alert-warning mb-3">Check the dates.</div>
            <div class="alert alert-danger" role="alert">Failed.</div>
            <div asp-validation-summary="ModelOnly" class="alert alert-danger"></div>
            <a class="alert-link" href="/x">more</a>
            """);

        diagnostics.Select(Line).Should().Equal(0, 2);
    }

    [HumansFact]
    public async Task Analyze_NestedConfirm_FiresOnControl()
    {
        var diagnostics = await RunAsync(ScreenRulesAnalyzer.DoubleConfirm, """
            <form method="post" data-confirm="Delete this?">
                <button type="submit" data-confirm="Really?">Delete</button>
            </form>
            <form method="post">
                <button type="submit" data-confirm="Delete that?">Delete</button>
            </form>
            """);

        Line(diagnostics.Should().ContainSingle().Subject).Should().Be(1);
    }

    [HumansFact]
    public async Task Analyze_ImageWithoutAlt_Fires()
    {
        var diagnostics = await RunAsync(ScreenRulesAnalyzer.NoTextAlternative, """
            <img src="/logo.png">
            <img src="/divider.png" alt="">
            """);

        Line(diagnostics.Should().ContainSingle().Subject).Should().Be(0);
    }

    [HumansFact]
    public async Task Analyze_IconOnlyButton_FiresWithoutName()
    {
        var diagnostics = await RunAsync(ScreenRulesAnalyzer.NoTextAlternative, """
            <button type="submit" class="btn btn-outline-danger btn-sm">
                <i class="fa-solid fa-trash"></i>
            </button>
            <button type="button" class="btn-close" data-bs-dismiss="modal"></button>
            <a class="btn btn-sm" href="/x"><i class="fa-solid fa-pen"></i></a>
            """);

        diagnostics.Select(Line).Should().Equal(0, 3, 4);
    }

    [HumansFact]
    public async Task Analyze_ButtonWithName_Ignored()
    {
        var diagnostics = await RunAsync(ScreenRulesAnalyzer.NoTextAlternative, """
            <button type="button" class="btn-close" aria-label="Close"></button>
            <button class="btn"><i class="fa-solid fa-trash"></i> Delete</button>
            <button class="btn"><i class="fa-solid fa-trash"></i> @Localizer["Delete"]</button>
            <button class="btn" title="Delete"><i class="fa-solid fa-trash"></i></button>
            <button class="btn"><i class="fa-solid fa-x"></i><span class="visually-hidden">Remove</span></button>
            <a href="/x"><i class="fa-solid fa-link"></i></a>
            """);

        diagnostics.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Analyze_InlineEventHandler_Fires()
    {
        var diagnostics = await RunAsync(ScreenRulesAnalyzer.InlineEventHandler, """
            <button type="button" onclick="go()">Go</button>
            <select name="x" ONCHANGE="this.form.submit()"></select>
            <script>el.onclick = go;</script>
            <div data-once="true"></div>
            """);

        diagnostics.Select(Line).Should().Equal(0, 1);
    }

    [HumansFact]
    public async Task Analyze_ExemptView_ReportsNothing()
    {
        var diagnostics = await RunAsync("""
            @* screen-rules: exempt (shows the don'ts on purpose) *@
            <h1>Don't</h1>
            <span class="badge bg-success" style="font-size: 2rem">Raw</span>
            <table></table>
            """);

        diagnostics.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Analyze_CommentsOrScript_Ignored()
    {
        var diagnostics = await RunAsync("""
            @* <table><h1>old</h1></table> *@
            <!-- <span class="badge bg-danger">x</span> -->
            <script>const html = '<table class="t"><span style="color:red">';</script>
            """);

        diagnostics.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Analyze_RazorQuotesInAttribute_ReadsNextAttribute()
    {
        var diagnostics = await RunAsync(ScreenRulesAnalyzer.OneOffStyle, """
            <span title="@(a > b ? "more \"x\"" : Localizer["Less"].Value)" style="color: red">x</span>
            """);

        Message(diagnostics.Should().ContainSingle().Subject).Should().Contain("inline style=");
    }

    [HumansFact]
    public async Task Analyze_FillerWordInNeutralResx_FiresWithKey()
    {
        const string resx = """
            <root>
              <data name="Teams_Saved" xml:space="preserve"><value>Team saved successfully.</value></data>
              <data name="Teams_Retry" xml:space="preserve"><value>Please try again.</value></data>
              <data name="Teams_Email_Invite_Body" xml:space="preserve"><value>Please join us.</value></data>
              <data name="Teams_Done" xml:space="preserve"><value>Team saved</value></data>
            </root>
            """;

        var neutral = await RunAsync(ScreenRulesAnalyzer.PoliteFiller, resx, "/src/Sections/Humans.Teams/TeamsResource.resx");
        var spanish = await RunAsync(ScreenRulesAnalyzer.PoliteFiller, resx, "/src/Sections/Humans.Teams/TeamsResource.es.resx");

        neutral.Select(Message).Should().SatisfyRespectively(
            m => m.Should().Contain("\"successfully\" in Teams_Saved"),
            m => m.Should().Contain("\"Please\" in Teams_Retry"));
        spanish.Should().BeEmpty();
    }
}
