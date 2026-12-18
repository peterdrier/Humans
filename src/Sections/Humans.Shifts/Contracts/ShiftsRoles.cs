using System.Security.Claims;
using Humans.Base.Authorization;

namespace Humans.Shifts.Contracts;

/// <summary>
/// Shifts' grantable roles and the signup-approver predicate used by Users' profile page.
/// </summary>
public static class ShiftsRoles
{
    /// <summary>
    /// Shifts Admin: system-wide shift management (rotas, departments, approvals) and the facilitation contact for
    /// onboarding humans.
    /// </summary>
    public const string ShiftsAdmin = "ShiftsAdmin";

    public static bool IsPrivilegedSignupApprover(ClaimsPrincipal user) =>
        RoleChecks.IsAdmin(user) || user.IsInRole(ShiftsAdmin);
}
