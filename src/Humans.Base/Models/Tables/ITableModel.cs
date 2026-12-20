using Humans.Base.ViewComponents;
using Microsoft.AspNetCore.Html;

namespace Humans.Base.Models.Tables;

/// <summary>
/// Non-generic render contract consumed by <c>Views/Shared/_Table.cshtml</c>, built via
/// <see cref="TableModel.For{TRow}"/>.
/// </summary>
public interface ITableModel
{
    TableMode Mode { get; }
    IReadOnlyList<ITableColumn> Columns { get; }
    IEnumerable<object> Rows { get; }
    int RowCount { get; }
    /// <summary>Custom empty text; empty means the shared view supplies its localized default.</summary>
    string EmptyMessage { get; }
    string? Id { get; }

    /// <summary>Extra classes appended to the canonical "table table-sm table-hover mb-0".</summary>
    string? ExtraCssClass { get; }

    /// <summary>Row POST forms submit in the background and swap in only this table (site.js).</summary>
    bool ActInPlace { get; }

    bool HasSearchBox { get; }
    string SearchParamName { get; }
    string? SearchValue { get; }
    string SearchPlaceholder { get; }

    /// <summary>Current sort state: client mode marks the caller-sorted column; server mode also echoes it as hidden form fields and toggles header links.</summary>
    string? SortBy { get; }
    bool SortDesc { get; }

    PagerViewModel? Pager { get; }
    IReadOnlyList<IReadOnlyList<TableFooterCell>> FooterRows { get; }

    /// <summary>Server mode: extra hidden form fields (e.g. pageSize) the filter form must preserve.</summary>
    IReadOnlyDictionary<string, string?> HiddenFields { get; }

    /// <summary>Server mode: caller-supplied extra filter controls rendered inside the GET form (invoked with null).</summary>
    Func<object?, IHtmlContent>? ExtraFilterContent { get; }

    string? RowHref(object row);
    string? RowCss(object row);

    /// <summary>Encoded <c>data-*</c> attributes for the row's <c>tr</c>, for page scripts that filter rows.</summary>
    IHtmlContent RowData(object row);

    /// <summary>Header row hidden visually (kept for screen readers); no sort controls or filter row.</summary>
    bool NoHeader { get; }

    /// <summary>Whether rows may carry an expandable detail row, so the table renders a toggle column.</summary>
    bool HasDetail { get; }

    /// <summary>The row's expandable detail content; null when it has none (no toggle).</summary>
    IHtmlContent? Detail(object row);

    /// <summary>Whether rows are grouped under heading rows; grouped tables don't client-sort.</summary>
    bool Grouped { get; }

    /// <summary>The row's group key; a heading row precedes each run of rows sharing a key.</summary>
    string? GroupKey(object row);

    /// <summary>Content of the heading row opened by this row.</summary>
    IHtmlContent GroupHeading(object row);

    /// <summary>Class of the heading row opened by this row; <c>table-light</c> unless the table sets one.</summary>
    string GroupHeadingCss(object row);

    /// <summary>Whether this row renders as its group's heading alone, with no cells of its own.</summary>
    bool HeadingOnly(object row);
}

/// <summary>Arguments for the Human view component in a <see cref="CellFormat.Human"/> cell.</summary>
public sealed record HumanCell(Guid UserId, HumanLayout Layout, HumanLink Link);

public sealed record TableFooterCell(string Text, string? CssClass = null);

public interface ITableColumn
{
    string Header { get; }
    CellFormat Format { get; }

    /// <summary>Sort key: identifies the initial client sort or the server sortBy query value; null = not server-sortable.</summary>
    string? SortKey { get; }

    /// <summary>Server mode: first click on an inactive column sorts descending (date/amount convention).</summary>
    bool SortDescFirst { get; }

    /// <summary>Client mode: whether the site.js sort engine binds to this header. Default true.</summary>
    bool ClientSortable { get; }

    /// <summary>data-sort-type for the client engine: "auto", "text", or "number".</summary>
    string SortType { get; }

    ColumnFilterKind FilterKind { get; }
    string? FilterParamName { get; }
    string? FilterValue { get; }
    IReadOnlyList<string> FilterOptions { get; }

    string? CellCssClass { get; }
    string? HeaderCssClass { get; }

    /// <summary>Where the cell goes when the table renders as phone cards; null = undeclared.</summary>
    PhonePriority? Phone { get; }

    /// <summary>Fully formatted cell content for one row.</summary>
    IHtmlContent Cell(object row);

    /// <summary>data-sort-value emitted on the td so dates/money sort correctly client-side; null = omit.</summary>
    string? SortValue(object row);

    /// <summary>A <see cref="CellFormat.Human"/> cell's member, rendered by the Human view component; null otherwise.</summary>
    HumanCell? Human(object row);
}
