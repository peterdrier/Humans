namespace Humans.Shifts.Services.Dtos;

internal enum CellKind { Empty, Arrival, Worked }

internal sealed record CellState(CellKind Kind, string? TeamColorHex = null)
{
    internal static CellState Empty { get; } = new(CellKind.Empty);
    internal static CellState Arrival { get; } = new(CellKind.Arrival);
    internal static CellState Worked(string colorHex) => new(CellKind.Worked, colorHex);
}
