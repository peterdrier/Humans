using Humans.Base.Authorization;
using Humans.Base.Constants;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Permissions.Contracts;

/// <summary>
/// The resource is the <see cref="Owner"/> the action is on. A system-wide permission has none, so its requirement
/// also works as a plain policy (<c>[Authorize(Policy = ...)]</c>).
/// </summary>
public sealed class PermissionRequirement(Permission permission) : IAuthorizationRequirement, IDescribedRequirement
{
    public string Key { get; } = permission.Key;

    public IReadOnlyList<string> Admits { get; } =
        [RoleNames.Admin, .. permission.AdminRoles, $"{permission.Key} holders"];
}
