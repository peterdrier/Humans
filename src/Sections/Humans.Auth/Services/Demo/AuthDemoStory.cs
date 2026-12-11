using Humans.Base.Demo;
using Humans.Permissions.Contracts;
using Humans.Teams.Contracts;

namespace Humans.Auth.Services.Demo;

/// <summary>
/// Teams Admin carries every system-wide permission (such as the early-entry roster), so the system role permissions
/// page and <c>/Permissions/Admin</c> show a role holding keys as data. A key an admin had already ticked is left alone
/// and never retired.
/// </summary>
internal sealed class AuthDemoStory(
    ISystemRoleManagement systemRoles,
    IEnumerable<ISectionPermissions> sections) : IDemoStory
{
    private const string KeyPrefix = "auth:role-permission:";

    private const string Role = TeamsRoles.TeamsAdmin;

    private static readonly DemoStoryKey StoryKey = new("auth");

    public DemoStoryKey Key => StoryKey;

    public IReadOnlyList<DemoStoryKey> After => [];

    public async Task TellAsync(IDemoWorld world, CancellationToken ct)
    {
        var systemWide = sections.SelectMany(s => s.Permissions).Where(p => p.OwnerKinds.Count == 0);
        foreach (var permission in systemWide)
        {
            await world.EnsureAsync(
                $"{KeyPrefix}{Role}:{permission.Key}",
                async (id, token) => (await systemRoles.GetRolePermissionsAsync(token)).Any(p => p.Id == id),
                (planned, token) => TickAsync(planned, permission.Key, world, token),
                ct);
        }
    }

    public async Task RetireAsync(IDemoWorld world, CancellationToken ct)
    {
        foreach (var (key, id) in await world.MadeAsync(KeyPrefix, ct))
        {
            var rows = await systemRoles.GetRolePermissionsAsync(ct);
            if (rows.FirstOrDefault(p => p.Id == id) is { } row)
            {
                var kept = rows
                    .Where(p => string.Equals(p.RoleName, row.RoleName, StringComparison.Ordinal) && p.Id != id)
                    .Select(p => p.PermissionKey)
                    .ToList();
                await systemRoles.SetRolePermissionsAsync(row.RoleName, kept, world.ActorUserId, ct);
            }

            await world.MarkRetiredAsync(key, ct);
        }
    }

    // Returns the planned id, which names no row, when it ticks nothing: the next run tries again and retiring skips it.
    private async Task<Guid> TickAsync(Guid planned, string permissionKey, IDemoWorld world, CancellationToken ct)
    {
        var carried = (await systemRoles.GetRolePermissionsAsync(ct))
            .Where(p => string.Equals(p.RoleName, Role, StringComparison.Ordinal))
            .Select(p => p.PermissionKey)
            .ToList();
        if (carried.Contains(permissionKey, StringComparer.Ordinal))
            return planned;

        await systemRoles.SetRolePermissionsAsync(Role, [.. carried, permissionKey], world.ActorUserId, ct);
        return (await systemRoles.GetRolePermissionsAsync(ct)).Single(p =>
            string.Equals(p.RoleName, Role, StringComparison.Ordinal)
            && string.Equals(p.PermissionKey, permissionKey, StringComparison.Ordinal)).Id;
    }
}
