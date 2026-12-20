using System.Text.Encodings.Web;
using Humans.Base.ViewComponents;
using Microsoft.AspNetCore.Html;

namespace Humans.Base.Models.Tables;

/// <summary>Entry point: <c>TableModel.For(rows).Column(...).Build()</c> in a view code block.</summary>
public static class TableModel
{
    public static TableModelBuilder<TRow> For<TRow>(IReadOnlyList<TRow> rows) where TRow : class => new(rows);
}

public sealed class TableModelBuilder<TRow> where TRow : class
{
    private readonly IReadOnlyList<TRow> _rows;
    private readonly List<TableColumn<TRow>> _columns = [];
    private readonly Dictionary<string, string?> _hiddenFields = [];
    private TableMode _mode = TableMode.Client;
    private string _emptyMessage = string.Empty;
    private string? _id;
    private string? _extraCssClass;
    private bool _actInPlace;
    private bool _hasSearchBox;
    private string _searchParamName = "search";
    private string? _searchValue;
    private string _searchPlaceholder = "Search...";
    private string? _sortBy;
    private bool _sortDesc;
    private PagerViewModel? _pager;
    private readonly List<IReadOnlyList<TableFooterCell>> _footerRows = [];
    private Func<object?, IHtmlContent>? _extraFilterContent;
    private Func<TRow, string?>? _rowHref;
    private Func<TRow, string?>? _rowCss;
    private readonly List<(string Name, Func<TRow, string?> Value)> _rowData = [];
    private bool _noHeader;
    private Func<TRow, IHtmlContent?>? _detail;
    private Func<TRow, string>? _groupKey;
    private Func<TRow, IHtmlContent>? _groupHeading;
    private Func<TRow, string?>? _groupHeadingCss;
    private Func<TRow, bool>? _headingOnly;

    internal TableModelBuilder(IReadOnlyList<TRow> rows) => _rows = rows;

    public TableModelBuilder<TRow> Column(
        string header, Func<TRow, object?> value, Action<TableColumnOptions>? configure = null)
    {
        var options = new TableColumnOptions();
        configure?.Invoke(options);
        _columns.Add(new TableColumn<TRow>(header, CellFormat.Text, value, template: null, options));
        return this;
    }

    /// <summary>
    /// A link cell: <paramref name="text"/> is formatted and sorted like a <see cref="Column"/> value,
    /// and links to <paramref name="href"/> when that returns a URL.
    /// </summary>
    public TableModelBuilder<TRow> Link(
        string header, Func<TRow, object?> text, Func<TRow, string?> href,
        Action<TableColumnOptions>? configure = null)
    {
        var options = new TableColumnOptions();
        configure?.Invoke(options);
        _columns.Add(new TableColumn<TRow>(header, CellFormat.Text, text, template: null, options, href));
        return this;
    }

    /// <summary>
    /// A member cell rendered by the Human view component, which shows the current name, so the
    /// column sorts by that rendered name. A null or empty id renders an em dash.
    /// </summary>
    public TableModelBuilder<TRow> Human(
        string header, Func<TRow, Guid?> userId, HumanLink link = HumanLink.Public,
        HumanLayout layout = HumanLayout.Text, Action<TableColumnOptions>? configure = null)
    {
        var options = new TableColumnOptions();
        configure?.Invoke(options);
        _columns.Add(new TableColumn<TRow>(header, CellFormat.Human, value: null, template: null, options,
            userId: userId, humanLayout: layout, humanLink: link));
        return this;
    }

    /// <summary>
    /// Razor-rendered cell. <paramref name="sortBy"/> gives client sorting a value other than
    /// the cell's visible text, such as a date or an amount. The value is written into the page
    /// as <c>data-sort-value</c>, so never pass one the page must not show, such as a stored name
    /// behind a <c>vc:human</c> cell: leave sortBy off and the column sorts by the rendered name.
    /// </summary>
    public TableModelBuilder<TRow> Template(
        string header, Func<TRow, IHtmlContent> template, Action<TableColumnOptions>? configure = null,
        Func<TRow, object?>? sortBy = null)
    {
        var options = new TableColumnOptions();
        configure?.Invoke(options);
        _columns.Add(new TableColumn<TRow>(header, CellFormat.Template, sortBy, template, options));
        return this;
    }

    public TableModelBuilder<TRow> RowHref(Func<TRow, string?> href) { _rowHref = href; return this; }
    public TableModelBuilder<TRow> RowCss(Func<TRow, string?> css) { _rowCss = css; return this; }

    /// <summary>Adds a <c>data-{name}</c> attribute to every row; call once per attribute.</summary>
    public TableModelBuilder<TRow> RowData(string name, Func<TRow, string?> value)
    {
        _rowData.Add((name, value));
        return this;
    }

    /// <summary>
    /// Hides the header row visually; screen readers still get the column headers. Column sorting and
    /// the client filter row need a visible header, so they are dropped; a search box still works.
    /// </summary>
    public TableModelBuilder<TRow> NoHeader() { _noHeader = true; return this; }

    /// <summary>
    /// Expandable per-row content (a Razor template, like <see cref="Template"/>), shown in a full-width
    /// row under its row and toggled by a button in a trailing column. Collapsed by default; a row whose
    /// content is null or blank gets no toggle. The detail row moves with its row under client sorting
    /// and hides with it under filtering.
    /// </summary>
    public TableModelBuilder<TRow> Detail(Func<TRow, IHtmlContent?> template)
    {
        _detail = template;
        return this;
    }

    /// <summary>
    /// Groups rows under full-width heading rows, one before each run of rows sharing a
    /// <paramref name="key"/>, so pass rows already ordered by group. The heading shows the key, or
    /// <paramref name="heading"/> rendered for the group's first row. Grouped tables don't client-sort;
    /// filtering hides a heading whose rows are all hidden. <paramref name="headingCss"/> replaces the heading
    /// row's <c>table-light</c> when it returns a class; a row for which <paramref name="headingOnly"/> is true
    /// renders as its group's heading alone, for a group with nothing under it.
    /// </summary>
    public TableModelBuilder<TRow> GroupBy(
        Func<TRow, string> key, Func<TRow, IHtmlContent>? heading = null,
        Func<TRow, string?>? headingCss = null, Func<TRow, bool>? headingOnly = null)
    {
        _groupKey = key;
        _groupHeading = heading;
        _groupHeadingCss = headingCss;
        _headingOnly = headingOnly;
        return this;
    }
    public TableModelBuilder<TRow> Empty(string message) { _emptyMessage = message; return this; }
    public TableModelBuilder<TRow> Id(string id) { _id = id; return this; }
    public TableModelBuilder<TRow> Css(string cssClass) { _extraCssClass = cssClass; return this; }

    /// <summary>
    /// POST forms in the rows submit in the background; when the action redirects back to this
    /// page, only this table is swapped in, so scroll, sort and filters survive. Without
    /// <see cref="Id"/> the table is matched by its position among the page's act-in-place tables;
    /// give it an id where tables render conditionally.
    /// </summary>
    public TableModelBuilder<TRow> ActInPlace() { _actInPlace = true; return this; }

    public TableModelBuilder<TRow> SearchBox(
        string paramName = "search", string? value = null, string placeholder = "Search...")
    {
        _hasSearchBox = true;
        _searchParamName = paramName;
        _searchValue = value;
        _searchPlaceholder = placeholder;
        return this;
    }

    public TableModelBuilder<TRow> ServerMode(string? sortBy, bool sortDesc, PagerViewModel? pager = null)
    {
        _mode = TableMode.Server;
        _sortBy = sortBy;
        _sortDesc = sortDesc;
        _pager = pager;
        return this;
    }

    public TableModelBuilder<TRow> HiddenField(string name, string? value)
    {
        _hiddenFields[name] = value;
        return this;
    }

    public TableModelBuilder<TRow> ExtraFilters(Func<object?, IHtmlContent> content)
    {
        _extraFilterContent = content;
        return this;
    }

    /// <summary>Adds one footer row; call again for each further row.</summary>
    public TableModelBuilder<TRow> Footer(params TableFooterCell[] cells)
    {
        _footerRows.Add(cells);
        return this;
    }

    /// <summary>
    /// Builds the table. In client mode, <paramref name="sortBy"/> names the already-sorted column's
    /// <see cref="TableColumnOptions.Sort"/> key; <paramref name="sortDesc"/> declares its direction.
    /// Rows stay in the caller's order. Server mode keeps the state supplied to <see cref="ServerMode"/>.
    /// </summary>
    public ITableModel Build(string? sortBy = null, bool sortDesc = false)
    {
        if (_mode == TableMode.Client)
        {
            _sortBy = sortBy;
            _sortDesc = sortDesc;
        }
        return new BuiltTableModel(this);
    }

    private sealed class BuiltTableModel(TableModelBuilder<TRow> b) : ITableModel
    {
        public TableMode Mode { get; } = b._mode;
        public IReadOnlyList<ITableColumn> Columns { get; } = b._columns;
        public IEnumerable<object> Rows { get; } = b._rows;
        public int RowCount { get; } = b._rows.Count;
        public string EmptyMessage { get; } = b._emptyMessage;
        public string? Id { get; } = b._id;
        public string? ExtraCssClass { get; } = b._extraCssClass;
        public bool ActInPlace { get; } = b._actInPlace;
        public bool HasSearchBox { get; } = b._hasSearchBox;
        public string SearchParamName { get; } = b._searchParamName;
        public string? SearchValue { get; } = b._searchValue;
        public string SearchPlaceholder { get; } = b._searchPlaceholder;
        public string? SortBy { get; } = b._sortBy;
        public bool SortDesc { get; } = b._sortDesc;
        public PagerViewModel? Pager { get; } = b._pager;
        public IReadOnlyList<IReadOnlyList<TableFooterCell>> FooterRows { get; } = b._footerRows;
        public IReadOnlyDictionary<string, string?> HiddenFields { get; } = b._hiddenFields;
        public Func<object?, IHtmlContent>? ExtraFilterContent { get; } = b._extraFilterContent;

        private readonly Func<TRow, string?>? _rowHref = b._rowHref;
        private readonly Func<TRow, string?>? _rowCss = b._rowCss;
        private readonly IReadOnlyList<(string Name, Func<TRow, string?> Value)> _rowData = b._rowData;
        private readonly Func<TRow, IHtmlContent?>? _detail = b._detail;
        private readonly Func<TRow, string>? _groupKey = b._groupKey;
        private readonly Func<TRow, IHtmlContent>? _groupHeading = b._groupHeading;
        private readonly Func<TRow, string?>? _groupHeadingCss = b._groupHeadingCss;
        private readonly Func<TRow, bool>? _headingOnly = b._headingOnly;

        public bool NoHeader { get; } = b._noHeader;
        public bool HasDetail => _detail is not null;
        public bool Grouped => _groupKey is not null;

        public string? RowHref(object row) => _rowHref?.Invoke((TRow)row);
        public string? RowCss(object row) => _rowCss?.Invoke((TRow)row);

        public IHtmlContent RowData(object row)
        {
            if (_rowData.Count == 0)
                return HtmlString.Empty;
            var attributes = _rowData.Select(d =>
                $" data-{HtmlEncoder.Default.Encode(d.Name)}=\"{HtmlEncoder.Default.Encode(d.Value((TRow)row) ?? string.Empty)}\"");
            return new HtmlString(string.Concat(attributes));
        }

        // Rendered once here so a blank template counts as no detail and the view writes it as-is.
        public IHtmlContent? Detail(object row)
        {
            if (_detail?.Invoke((TRow)row) is not { } content)
                return null;
            using var writer = new StringWriter();
            content.WriteTo(writer, HtmlEncoder.Default);
            var html = writer.ToString();
            return string.IsNullOrWhiteSpace(html) ? null : new HtmlString(html);
        }

        public string? GroupKey(object row) => _groupKey?.Invoke((TRow)row);

        public IHtmlContent GroupHeading(object row) =>
            _groupHeading?.Invoke((TRow)row)
            ?? new HtmlString(HtmlEncoder.Default.Encode(GroupKey(row) ?? string.Empty));

        public string GroupHeadingCss(object row) => _groupHeadingCss?.Invoke((TRow)row) ?? "table-light";

        public bool HeadingOnly(object row) => _headingOnly?.Invoke((TRow)row) ?? false;
    }
}
