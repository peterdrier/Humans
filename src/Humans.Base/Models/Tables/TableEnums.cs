namespace Humans.Base.Models.Tables;

public enum TableMode
{
    /// <summary>All rows rendered; sorting/filtering happen in the browser (site.js). The default.</summary>
    Client,

    /// <summary>Sorting/filtering/paging round-trip via query params; renderer emits sort links + GET filter form.</summary>
    Server,
}

public enum CellFormat
{
    Text,
    Date,
    DateTime,
    Currency,
    Number,
    EnumBadge,
    BoolIcon,
    Human,
    Template,
}

public enum ColumnFilterKind
{
    None,
    Text,
    Select,
}

/// <summary>
/// Where a column's cell goes when its table renders as one card per row on a phone.
/// Declaring any priority opts the table into phone cards; its undeclared columns read as <see cref="Key"/>.
/// </summary>
public enum PhonePriority
{
    /// <summary>The card's title.</summary>
    Primary,

    /// <summary>Shown on the card, labelled with the column header.</summary>
    Key,

    /// <summary>Labelled, and collapsed behind the card's Details toggle.</summary>
    Detail,

    /// <summary>Row controls, shown as full-width buttons at the foot of the card.</summary>
    Action,
}
