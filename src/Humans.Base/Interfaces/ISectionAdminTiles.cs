namespace Humans.Base.Interfaces;

/// <summary>How prominently a tile renders.</summary>
public enum TileSeverity
{
    Normal,
    Warning,
    Critical
}

/// <summary>
/// One summary tile on the admin dashboard. The value delegate returns pre-formatted display
/// text, so no section type crosses the boundary.
/// </summary>
/// <remarks>
/// A tile with tools contributes an Operations row, or header shortcuts if it has no delegate.
/// A delegate returning null hides the row. Tiles without tools are supporting statistics.
/// </remarks>
public sealed record AdminTile(
    string Key,
    string Label,
    Func<IServiceProvider, CancellationToken, ValueTask<AdminTileValue?>>? Value,
    string? Policy = null,
    int Weight = 0)
{
    /// <summary>Section-owned destinations. Each link keeps its own visibility rules.</summary>
    public IReadOnlyList<AdminNavItem> Tools { get; init; } = [];
}

/// <summary>A tile's rendered value: the display text, an optional sub-line, and its severity.</summary>
/// <remarks>
/// <paramref name="Secondary"/> supplies a supporting figure or state beside the main value.
/// </remarks>
public sealed record AdminTileValue(
    string Display,
    string? Detail = null,
    TileSeverity Severity = TileSeverity.Normal,
    string? Secondary = null);

/// <summary>The admin dashboard tiles a section contributes.</summary>
public interface ISectionAdminTiles : ISectionContribution
{
    IEnumerable<AdminTile> Tiles();
}
