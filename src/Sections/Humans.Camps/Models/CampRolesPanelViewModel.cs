using Humans.Camps.Services;

namespace Humans.Camps.Models;

internal sealed class CampRolesPanelViewModel
{
    public required IReadOnlyList<CampRolesPanelRow> Rows { get; init; }
    public required bool CanManage { get; init; }
}
