using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Humans.Analyzers.Internal;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Humans.Analyzers;

/// <summary>
/// The screen rules (<c>docs/design/screen-rules.md</c>) a machine can check from a view's markup, plus R69 over the
/// neutral resx text. Suggestions until the flip to warnings; <c>-p:ScreenRulesAsWarnings=true</c> shows them as
/// warnings now.
/// </summary>
/// <remarks>
/// Reads the files themselves: the Razor SDK hands every <c>.cshtml</c> to the compilation as an additional file, and
/// <c>src/Directory.Build.props</c> adds each neutral <c>.resx</c>. Markup literals in Razor-generated code carry no
/// line mapping back to the view. A view holding <c>@* screen-rules: exempt (why) *@</c> is skipped whole.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ScreenRulesAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor OneOffStyle = ScreenRule.Create(
        "HUM0058", "R76", "Hand-picked styling in a view",
        "{0}: use a Bootstrap utility, a shared component or a --h-* token");

    public static readonly DiagnosticDescriptor RawBadge = ScreenRule.Create(
        "HUM0059", "R59", "Raw Bootstrap badge in a view",
        "a raw coloured badge: show a state with <status-badge value=\"@...\" />, leave a count or category uncoloured, and make a count that asks for action <span class=\"badge bg-warning text-dark\">@x.PendingCount</span>, or <span class=\"badge bg-danger\">@x.FailedCount</span> when it reports a failure or something urgent");

    public static readonly DiagnosticDescriptor HandWrittenTable = ScreenRule.Create(
        "HUM0060", "R53", "Hand-written table in a view",
        "a hand-written <table>: build the list with TableModel.For(...) and the _Table partial, or mark a table a page script rewrites with @* screen-rules: hand-written table (why) *@ right above it");

    public static readonly DiagnosticDescriptor PageTitle = ScreenRule.Create(
        "HUM0061", "R11", "Bare h1 in a view",
        "a bare <h1>: give the page its title with <page-header>, or <page-hero> on a landing or message page, which renders its one <h1>");

    public static readonly DiagnosticDescriptor HandRolledBreadcrumb = ScreenRule.Create(
        "HUM0062", "R19", "Hand-rolled breadcrumb",
        "a hand-rolled breadcrumb: fill @section Crumbs and let the layout's Breadcrumb component draw it");

    public static readonly DiagnosticDescriptor AsteriskMark = ScreenRule.Create(
        "HUM0063", "R35", "Field marked by an asterisk alone",
        "an asterisk alone marks this field: write \"(optional)\" after the label of a field that may be left empty");

    public static readonly DiagnosticDescriptor AlertWithoutRole = ScreenRule.Create(
        "HUM0064", "R45", "Alert without a role",
        "an alert with no role: add role=\"alert\" to an error, role=\"status\" to anything else");

    public static readonly DiagnosticDescriptor NestedConfirm = ScreenRule.Create(
        "HUM0066", "R49", "A confirm question that is never asked",
        "data-confirm inside a <form> that has its own is never asked: only the form asks. Keep one.");

    public static readonly DiagnosticDescriptor PoliteFiller = ScreenRule.Create(
        "HUM0067", "R69", "Filler word in screen text",
        "\"{0}\" in {1}: say what happened, plainly (\"Team saved\")");

    public static readonly DiagnosticDescriptor NoTextAlternative = ScreenRule.Create(
        "HUM0069", "R82", "Image or icon button without a text alternative",
        "{0}");

    public static readonly DiagnosticDescriptor InlineEventHandler = ScreenRule.Create(
        "HUM0070", "R86", "Inline event handler",
        "'{0}' is blocked by the content security policy, so the control does nothing: use a data-* attribute and addEventListener in a script");

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);

    private static readonly Regex Exempt = new(@"@\*\s*screen-rules:\s*exempt\b", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex FontSize = Token(@"fs-[1-6]");
    private static readonly Regex IconSize = Token(@"fa-(?:[2-9]|10)x");
    private static readonly Regex Display = Token(@"display-[1-6]");
    private static readonly Regex HardColour = Token(@"(?:text-white|bg-dark|bg-white|bg-light|text-bg-[a-z]+|[a-z]+(?:-[a-z]+)*-subtle)");
    private static readonly Regex Badge = Token("badge");
    // Toned colours only: bg-secondary and bg-light are the house's plain badge, right for a count or a category.
    private static readonly Regex BadgeColour = Token(@"(?:text-bg-|bg-)(?:primary|success|danger|warning|info|dark|@)");
    private static readonly Regex Amber = Token("bg-warning");
    private static readonly Regex DarkText = Token("text-dark");
    private static readonly Regex Red = Token("bg-danger");
    // The one Razor value of an attention count: a name ending in Count, bare or as a localizer's argument.
    private static readonly Regex CountValue = new(
        @"^@(?:(?:[A-Za-z_]\w*\.)*\w*Count(?![\w(\[]|\.[A-Za-z_])|\w*Localizer\[\s*""[^""]*""\s*,\s*(?:[A-Za-z_]\w*\.)*\w*Count\s*\])",
        RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex TableMark = new(@"^@\*\s*screen-rules:\s*hand-written table\s*\([^()]*\w[^()]*\)\s*\*@$", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex VisuallyHidden = Token("visually-hidden");
    private static readonly Regex DataDrivenSize = new(@"^\s*(?:width|height)\s*:.*@", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex HeaderLoop = new(@"<thead\b(?:(?!</thead>).)*@for", RegexOptions.CultureInvariant | RegexOptions.Singleline, Timeout);
    private static readonly Regex Breadcrumb = Token("breadcrumb");
    private static readonly Regex Alert = Token("alert");
    private static readonly Regex AlertTone = Token(@"alert-(?:primary|secondary|success|danger|warning|info|light|dark|@)");
    private static readonly Regex Button = Token("btn");
    private static readonly Regex Hex = new(@"(?<![\w&#-])#(?:[0-9a-fA-F]{8}|[0-9a-fA-F]{6}|[0-9a-fA-F]{3,4})(?![\w-])", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex Asterisk = new(@"\G\s*\*\s*</", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex NonBreakingSpace = new(@"&nbsp;|&#160;", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex EventHandler = new(
        @"^on(?:click|dblclick|submit|change|input|load|error|focus|blur|focusin|focusout|key(?:down|up|press)|mouse[a-z]+|reset|select|scroll|toggle|invalid|paste|copy|cut|contextmenu|drag[a-z]*|drop|touch[a-z]+|wheel|pointer[a-z]+|beforeunload|unload|abort|resize)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, Timeout);
    private static readonly Regex CultureResx = new(@"\.[a-z]{2}(?:-[A-Za-z]{2,4})?\.resx$", RegexOptions.CultureInvariant, Timeout);
    private static readonly Regex ResxEntry = new(
        @"<data\s+name=""(?<key>[^""]+)""[^>]*>\s*<value>(?<value>.*?)</value>",
        RegexOptions.CultureInvariant | RegexOptions.Singleline, Timeout);
    private static readonly Regex Filler = new(@"\b(?:successfully|please|oops|sorry)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, Timeout);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        OneOffStyle, RawBadge, HandWrittenTable, PageTitle, HandRolledBreadcrumb, AsteriskMark, AlertWithoutRole,
        NestedConfirm, PoliteFiller, NoTextAlternative, InlineEventHandler,
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterAdditionalFileAction(AnalyzeFile);
    }

    /// <summary>True when the view opts out with <c>@* screen-rules: exempt (why) *@</c>.</summary>
    internal static bool IsExempt(string viewText) => Exempt.IsMatch(viewText);

    private static Regex Token(string pattern) =>
        new(@"(?<![\w-])" + pattern + @"(?![\w-])", RegexOptions.CultureInvariant, Timeout);

    private static void AnalyzeFile(AdditionalFileAnalysisContext context)
    {
        var file = context.AdditionalFile;
        var isView = file.Path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase);
        var isResx = file.Path.EndsWith(".resx", StringComparison.OrdinalIgnoreCase) && !CultureResx.IsMatch(file.Path);
        if ((!isView && !isResx) || file.GetText(context.CancellationToken) is not { } text)
            return;

        var source = text.ToString();
        var report = new Reporter(context, file.Path, text);
        if (isResx)
        {
            AnalyzeResx(source, report);
            return;
        }

        if (IsExempt(source))
            return;

        var view = ViewMarkup.Parse(source);
        var path = file.Path.Replace('\\', '/');
        foreach (var tag in view.Tags)
        {
            if (tag.IsEnd)
                continue;

            CheckStyle(tag, report);
            CheckClasses(view, tag, path, report);
            CheckEventHandlers(tag, report);

            if (tag.IsNamed("table"))
                CheckTable(source, view, tag, path, report);
            // A tab hub's title is its tabs; its hidden <h1> names the page for screen readers.
            else if (tag.IsNamed("h1") && !(tag.Attribute("class") is { Value: { } h1Class } && VisuallyHidden.IsMatch(h1Class)))
                report.At(PageTitle, tag.Start + 1, tag.Name.Length);
            else if (tag.IsNamed("img") && tag.Attribute("alt") is null)
                report.At(NoTextAlternative, tag.Start + 1, tag.Name.Length, "an <img> with no alt: describe it, or alt=\"\" when it is decoration");
            else if (tag.IsNamed("form") && tag.Attribute("data-confirm") is not null)
                CheckNestedConfirm(view, tag, report);

            if (IsButton(tag))
                CheckButtonName(view, tag, report);
            if (Asterisk.Match(view.Text, tag.End).Success && !tag.IsNamed("label"))
                report.At(AsteriskMark, tag.End, view.Text.IndexOf('*', tag.End) - tag.End + 1);
        }

        foreach (var (start, end) in view.StyleBodies)
            CheckStyleBody(view.Text, start, end, report);
    }

    /// <summary>
    /// R53. Not a list of rows, so not a <c>_Table</c>: a matrix (a calendar, a heatmap, a grid question), whose
    /// header columns come from a loop; a table nested in a table, or holding one; a table with <c>rowspan</c>; and a
    /// table marked <c>@* screen-rules: hand-written table (why) *@</c> directly above, which a page script rewrites
    /// row by row or opens a panel under a row of.
    /// </summary>
    private static void CheckTable(string source, ViewMarkup view, ViewTag table, string path, Reporter report)
    {
        if (path.EndsWith("/Views/Shared/_Table.cshtml", StringComparison.OrdinalIgnoreCase))
            return;
        if (view.Content(table) is { } content && HeaderLoop.IsMatch(view.Text.Substring(content.Start, content.End - content.Start)))
            return;
        if (IsNestedOrSpanned(view, table) || IsMarked(source, table))
            return;

        report.At(HandWrittenTable, table.Start + 1, table.Name.Length);
    }

    private static bool IsNestedOrSpanned(ViewMarkup view, ViewTag table)
    {
        var own = view.Content(table);
        foreach (var tag in view.Tags)
        {
            if (tag.IsEnd || ReferenceEquals(tag, table))
                continue;

            var inside = own is { } c && tag.Start >= c.Start && tag.Start < c.End;
            if (tag.IsNamed("table")
                    ? inside || (view.Content(tag) is { } other && table.Start >= other.Start && table.Start < other.End)
                    : inside && tag.Attribute("rowspan") is not null)
                return true;
        }

        return false;
    }

    /// <summary>The table's own marker: the Razor comment right before it, with a reason in its brackets.</summary>
    private static bool IsMarked(string source, ViewTag table)
    {
        var before = source.Substring(0, table.Start).TrimEnd();
        if (!before.EndsWith("*@", StringComparison.Ordinal))
            return false;

        var open = before.LastIndexOf("@*", StringComparison.Ordinal);
        return open >= 0 && TableMark.IsMatch(before.Substring(open));
    }

    private static void CheckStyle(ViewTag tag, Reporter report)
    {
        if (tag.Attribute("style") is not { Value: { } value } style)
            return;

        // Allowed: a component's own custom property (style="--stats-cols: 3"), and a width or height that is data
        // (a bar's fill, style="width: @pct%").
        foreach (var declaration in value.Split(';'))
        {
            var trimmed = declaration.Trim();
            if (trimmed.Length > 0 && !trimmed.StartsWith("--", StringComparison.Ordinal) && !DataDrivenSize.IsMatch(trimmed))
            {
                report.At(OneOffStyle, style.NameStart, style.Name.Length, "an inline style=");
                return;
            }
        }
    }

    private static void CheckClasses(ViewMarkup view, ViewTag tag, string path, Reporter report)
    {
        if (tag.Attribute("class") is not { Value: { } value } classes || tag.IsNamed("status-badge"))
            return;

        // A badge's colour is R59's: R76 leaves it alone.
        var isBadge = Badge.IsMatch(value);
        if (isBadge && BadgeColour.IsMatch(value) && !IsAttentionCount(view, tag, value))
            report.At(RawBadge, classes.ValueStart + Badge.Match(value).Index, "badge".Length);

        var isHeading = tag.Name.Length == 2 && tag.Name[0] is 'h' or 'H' && tag.Name[1] is >= '1' and <= '6';
        ReportTokens(FontSize, value, classes, report, "a hand-picked font size ({0})");
        ReportTokens(IconSize, value, classes, report, "a hand-picked icon size ({0})");
        if (!isHeading)
            ReportTokens(Display, value, classes, report, "display type ({0}) off a heading");
        if (!isBadge)
            ReportTokens(HardColour, value, classes, report, "a hard colour ({0})");

        if (Breadcrumb.Match(value) is { Success: true } crumb && path.IndexOf("/Components/Breadcrumb/", StringComparison.OrdinalIgnoreCase) < 0)
            report.At(HandRolledBreadcrumb, classes.ValueStart + crumb.Index, crumb.Length);

        if (Alert.IsMatch(value) && AlertTone.IsMatch(value) && tag.Attribute("role") is null)
            report.At(AlertWithoutRole, classes.ValueStart + AlertTone.Match(value).Index, AlertTone.Match(value).Length);
    }

    /// <summary>
    /// R60: a count that asks for action (pending, unmatched) may be amber, <c>badge bg-warning text-dark</c>, and one
    /// that reports a failure or something urgent may be red, <c>badge bg-danger</c>. Either holds a single Razor value
    /// whose name ends in <c>Count</c>, words around it allowed. A state is still a <c>&lt;status-badge&gt;</c>.
    /// </summary>
    private static bool IsAttentionCount(ViewMarkup view, ViewTag badge, string classes)
    {
        if (classes.IndexOf('@') >= 0 || BadgeColour.Matches(classes).Count != 1)
            return false;
        if (!Red.IsMatch(classes) && !(Amber.IsMatch(classes) && DarkText.IsMatch(classes)))
            return false;
        if (view.Content(badge) is not { } content)
            return false;

        var text = view.Text.Substring(content.Start, content.End - content.Start).Replace("@@", "");
        var at = text.IndexOf('@');
        return at >= 0 && text.IndexOf('@', at + 1) < 0 && CountValue.IsMatch(text.Substring(at));
    }

    private static void ReportTokens(Regex token, string value, ViewAttribute classes, Reporter report, string what)
    {
        foreach (Match match in token.Matches(value))
            report.At(OneOffStyle, classes.ValueStart + match.Index, match.Length, string.Format(System.Globalization.CultureInfo.InvariantCulture, what, match.Value));
    }

    private static void CheckEventHandlers(ViewTag tag, Reporter report)
    {
        foreach (var attribute in tag.Attributes)
        {
            if (EventHandler.IsMatch(attribute.Name))
                report.At(InlineEventHandler, attribute.NameStart, attribute.Name.Length, attribute.Name);
        }
    }

    private static void CheckNestedConfirm(ViewMarkup view, ViewTag form, Reporter report)
    {
        if (view.Content(form) is not { } content)
            return;

        foreach (var tag in view.Tags)
        {
            if (!tag.IsEnd && tag.Start >= content.Start && tag.Start < content.End && tag.Attribute("data-confirm") is { } confirm)
                report.At(NestedConfirm, confirm.NameStart, confirm.Name.Length);
        }
    }

    private static bool IsButton(ViewTag tag) =>
        tag.IsNamed("button") || (tag.IsNamed("a") && tag.Attribute("class") is { Value: { } value } && Button.IsMatch(value));

    /// <summary>R82: a button whose content is only icons, or nothing, and that has no name of its own.</summary>
    private static void CheckButtonName(ViewMarkup view, ViewTag button, Reporter report)
    {
        if (HasName(button) || view.Content(button) is not { } content)
            return;

        var text = view.Text.ToCharArray(content.Start, content.End - content.Start);
        foreach (var tag in view.Tags)
        {
            if (tag.Start < content.Start || tag.Start >= content.End)
                continue;
            if (HasName(tag) || tag.Attribute("alt") is not null)
                return;
            for (var i = tag.Start; i < Math.Min(tag.End, content.End); i++)
                text[i - content.Start] = ' ';
        }

        // Any Razor in the content may well be its text: only plain markup is judged.
        var rest = NonBreakingSpace.Replace(new string(text), " ");
        if (rest.Trim().Length == 0)
            report.At(NoTextAlternative, button.Start + 1, button.Name.Length, "a button with only an icon or nothing inside has no accessible name: add aria-label");
    }

    private static bool HasName(ViewTag tag) =>
        tag.Attribute("aria-label") is not null || tag.Attribute("aria-labelledby") is not null || tag.Attribute("title") is not null;

    /// <summary>R76 hex colours in a view's own CSS: a declaration's value, not an <c>#id</c> selector or a token's fallback.</summary>
    private static void CheckStyleBody(string text, int start, int end, Reporter report)
    {
        var css = text.Substring(start, end - start);
        foreach (Match match in Hex.Matches(css))
        {
            var before = css.LastIndexOfAny(['{', '}', ';', ':'], Math.Max(0, match.Index - 1));
            var after = css.IndexOfAny(['{', '}', ';'], match.Index);
            var inDeclaration = before >= 0 && css[before] == ':' && (after < 0 || css[after] != '{');
            var fallback = css.LastIndexOf("var(", match.Index, StringComparison.Ordinal) is var v and >= 0
                           && css.IndexOf(')', v) > match.Index;
            if (inDeclaration && !fallback)
                report.At(OneOffStyle, start + match.Index, match.Length, $"a hex colour ({match.Value})");
        }
    }

    private static void AnalyzeResx(string source, Reporter report)
    {
        foreach (Match entry in ResxEntry.Matches(source))
        {
            // An email is not a screen.
            if (entry.Groups["key"].Value.IndexOf("_Email_", StringComparison.Ordinal) >= 0)
                continue;

            var value = entry.Groups["value"];
            foreach (Match word in Filler.Matches(value.Value))
                report.At(PoliteFiller, value.Index + word.Index, word.Length, word.Value, entry.Groups["key"].Value);
        }
    }

    private sealed class Reporter(AdditionalFileAnalysisContext context, string path, SourceText text)
    {
        public void At(DiagnosticDescriptor rule, int start, int length, params object[] args)
        {
            var span = new TextSpan(start, Math.Max(0, length));
            var location = Location.Create(path, span, text.Lines.GetLinePositionSpan(span));
            context.ReportDiagnostic(Diagnostic.Create(rule, location, args));
        }
    }
}
