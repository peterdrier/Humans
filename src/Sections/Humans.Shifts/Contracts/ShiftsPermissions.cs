namespace Humans.Shifts.Contracts;

/// <summary>
/// The permission key Shifts checks, declared by its <c>Section</c>. Held on a team, it reaches its sub-teams.
/// </summary>
public static class ShiftsPermissions
{
    /// <summary>
    /// Create and edit the team's rotas and shifts, email its volunteers, and approve, refuse and voluntell its signups.
    /// Shifts Admin holds it everywhere.
    /// </summary>
    public const string Manage = "Shifts.Manage";
}
