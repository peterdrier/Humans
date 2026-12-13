using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Issues.Domain;
using Humans.Users.Contracts;

namespace Humans.Issues.Services;

/// <summary>The signed-in caller as Issues judges them: their account and their active system roles.</summary>
internal sealed record IssueViewer(Guid UserId, IReadOnlyList<string> Roles)
{
    public bool IsAdmin => Roles.Contains(RoleNames.Admin, StringComparer.Ordinal);
}

/// <summary>
/// Reads the caller and their roles from Auth's role cache, so a page, an API key and the MCP server reach exactly the
/// same issues.
/// </summary>
internal sealed class IssuesCaller(
    ICurrentUserContext caller, IUserService users, ISystemRoleService roles, IssueSectionRouting routing)
{
    /// <summary>The caller's account, the survivor for a merged-away cookie; null for nobody and system callers.</summary>
    public async Task<IssueViewer?> GetAsync(CancellationToken ct = default)
    {
        if (caller.UserId is not { } id || (await users.GetUserInfoAsync(id, ct))?.Id is not { } userId)
            return null;
        var held = await roles.GetActiveForUserAsync(userId, ct);
        return new IssueViewer(userId, [.. held.Select(r => r.RoleName)]);
    }

    public async Task<IssueViewer> RequireAsync(CancellationToken ct = default) =>
        await GetAsync(ct) ?? throw new AccessDeniedException("Only a signed-in member does this.");

    /// <summary>Mutate an issue in <paramref name="section"/>, or comment on it as a non-reporter.</summary>
    public async Task<bool> CanHandleAsync(string? section, CancellationToken ct = default) =>
        await GetAsync(ct) is { } viewer && routing.CanHandle(section, viewer.Roles);
}
