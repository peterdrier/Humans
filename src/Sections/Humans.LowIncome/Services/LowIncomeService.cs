using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Interfaces;
using Humans.Grants.Contracts;
using Humans.Users.Contracts;

namespace Humans.LowIncome.Services;

/// <summary>
/// Only an Admin decides who gets the Low Income grant. Grants trusts that decision and audits it as the Admin.
/// </summary>
internal sealed class LowIncomeService(
    IGrantWrite grants,
    ICurrentUserContext caller,
    IUserService users,
    ISystemRoleService roles) : IApplicationService
{
    public async Task<GrantIssueResult> GiveAsync(Guid userId, CancellationToken ct = default) =>
        await grants.IssueAsync(Section.SourceKey, userId, sourceRef: null, await RequireAdminAsync(ct), ct);

    public async Task<GrantRevokeResult> RemoveAsync(Guid userId, string? reason, CancellationToken ct = default) =>
        await grants.RevokeAsync(Section.SourceKey, userId, reason, await RequireAdminAsync(ct), ct);

    private async Task<Guid> RequireAdminAsync(CancellationToken ct)
    {
        var userId = caller.RequireUserId();
        var adminId = (await users.GetUserInfoAsync(userId, ct))?.Id ?? userId;
        if (!await roles.IsUserAdminAsync(adminId, ct))
            throw new AccessDeniedException("Only an Admin gives or removes a Low Income grant.");
        return adminId;
    }
}
