using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Grants.Authorization;
using Humans.Users.Contracts;

namespace Humans.Grants.Services;

/// <summary>
/// Grants Admin or Admin changes every program; a program's managers issue, revoke and resend on it. Board only
/// reads, so it is never admitted here.
/// </summary>
internal sealed class GrantsCaller(ICurrentUserContext caller, IUserService users, ISystemRoleService roles)
{
    public async Task<Guid> RequireAdministratorAsync(CancellationToken ct = default)
    {
        var person = await RequirePersonAsync(ct);
        if (!await AdministersAsync(person.Id, ct))
            throw new AccessDeniedException("Only an Admin or a Grants Admin changes grant programs.");
        return person.Id;
    }

    /// <summary>A merged-away id still counts as a manager of the programs it was named on.</summary>
    public async Task<Guid> RequireManagerAsync(IEnumerable<Guid> managerIds, CancellationToken ct = default)
    {
        var person = await RequirePersonAsync(ct);
        if (!person.AllUserIds.Any(managerIds.Contains) && !await AdministersAsync(person.Id, ct))
            throw new AccessDeniedException("Only this program's managers, a Grants Admin or an Admin act on its grants.");
        return person.Id;
    }

    private async Task<bool> AdministersAsync(Guid userId, CancellationToken ct) =>
        await roles.IsUserAdminAsync(userId, ct) || await roles.HasActiveRoleAsync(userId, GrantsRoles.GrantsAdmin, ct);

    /// <summary>The caller's account, the survivor for a merged-away cookie.</summary>
    private async Task<UserInfo> RequirePersonAsync(CancellationToken ct) =>
        caller.UserId is { } id && await users.GetUserInfoAsync(id, ct) is { } person
            ? person
            : throw new AccessDeniedException("Only a signed-in member does this.");
}
