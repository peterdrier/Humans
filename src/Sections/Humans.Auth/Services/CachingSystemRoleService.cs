using Humans.Auth.Contracts;
using Humans.Base.Caching;
using Humans.Base.Constants;
using Humans.Base.Interfaces.Caching;
using Humans.Permissions.Contracts;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using Humans.Teams.Contracts;

namespace Humans.Auth.Services;

/// <summary>
/// Caches each person's active roles under their user id, so a role check is one lookup; ended and future rows are
/// not held. <c>SystemRoleService</c> clears it right after each repository write (merge and erasure included, which
/// bypass this decorator), because the Board team sync inside Assign/Revoke must read the new rows. This decorator also
/// evicts after successful or uncertain writes; explicit refusals and zero-row revocations preserve the warmed snapshot.
/// A role also starts or ends on its date with no write, so a read past the next such date reloads. The roles'
/// permission keys are a second, lazy snapshot that every key change clears; with the held roles they make Auth a
/// permission source.
/// </summary>
internal sealed class CachingSystemRoleService
    : TrackedCache<Guid, HeldRoles>,
      ISystemRoleManagement,
      IPermissionSource
{
    public const string InnerServiceKey = "system-role-inner";

    private const byte RolePermissionsKey = 0;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IClock _clock;
    private readonly RolePermissionCache _rolePermissions;
    private Instant? _nextChange;

    public CachingSystemRoleService(
        IServiceScopeFactory scopeFactory,
        IClock clock,
        ILogger<CachingSystemRoleService> logger)
        : base("Auth.HeldRoles", warmOnStartup: true, logger)
    {
        _scopeFactory = scopeFactory;
        _clock = clock;
        _rolePermissions = new RolePermissionCache(
            ct => WithInnerAsync(inner => inner.GetRolePermissionsAsync(ct)), logger);
    }

    public ICacheStats RolePermissionStats => _rolePermissions;

    /// <summary>For a write that did not come through this service: the role key handover.</summary>
    internal void ReloadRolePermissions() => _rolePermissions.Clear();

    /// <summary>
    /// Moves with either snapshot, and once a role has started or ended on its date: that changes the holdings with
    /// no write, and the next read reloads.
    /// </summary>
    public long Version =>
        Generation + _rolePermissions.Generation
        + (_nextChange is { } next && next <= _clock.GetCurrentInstant() ? 1 : 0);

    public async Task<IReadOnlyDictionary<string, int>> GetActiveCountsByRoleAsync(CancellationToken ct = default) =>
        (await HeldAsync(ct))
            .SelectMany(held => held.Roles)
            .GroupBy(role => role.RoleName, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

    protected override async Task WarmAllAsync(Action<Guid, HeldRoles> publish, CancellationToken ct)
    {
        var now = _clock.GetCurrentInstant();
        var (items, _) = await WithInnerAsync(inner => inner.GetFilteredAsync(
            roleFilter: null,
            activeOnly: false,
            page: 1,
            pageSize: int.MaxValue,
            now: now,
            ct: ct));

        var active = items.Where(item => item.IsActive(now)).ToList();
        _nextChange = items.Where(item => item.ValidFrom > now).Select(item => (Instant?)item.ValidFrom)
            .Concat(active.Select(item => item.ValidTo))
            .Where(at => at is not null)
            .Min();

        foreach (var person in active.GroupBy(item => item.UserId))
            publish(person.Key, new HeldRoles([.. person.Select(item => new SystemRoleSnapshot(item.RoleName, item.ValidTo))]));
    }

    public Task<(IReadOnlyList<SystemRoleSummarySnapshot> Items, int TotalCount)> GetFilteredAsync(
        string? roleFilter, bool activeOnly, int page, int pageSize, Instant now,
        CancellationToken ct = default) =>
        WithInnerAsync(inner => inner.GetFilteredAsync(roleFilter, activeOnly, page, pageSize, now, ct));

    public Task<SystemRoleDetailSnapshot?> GetByIdAsync(Guid assignmentId, CancellationToken ct = default) =>
        WithInnerAsync(inner => inner.GetByIdAsync(assignmentId, ct));

    public Task<IReadOnlyList<SystemRoleSummarySnapshot>> GetByUserIdAsync(Guid userId, CancellationToken ct = default) =>
        WithInnerAsync(inner => inner.GetByUserIdAsync(userId, ct));

    public Task<SystemRoleResult> AssignRoleAsync(
        Guid userId, string roleName, Guid assignerId, string? notes,
        CancellationToken ct = default) =>
        MutateAsync(inner => inner.AssignRoleAsync(userId, roleName, assignerId, notes, ct), static result => result.Success);

    public Task<SystemRoleResult> RevokeRoleAsync(
        Guid assignmentId, Guid revokerId, string? notes,
        CancellationToken ct = default) =>
        MutateAsync(inner => inner.RevokeRoleAsync(assignmentId, revokerId, notes, ct), static result => result.Success);

    public Task<bool> IsUserAdminAsync(Guid userId, CancellationToken cancellationToken = default) =>
        HasActiveRoleAsync(userId, RoleNames.Admin, cancellationToken);

    public Task<bool> IsUserBoardMemberAsync(Guid userId, CancellationToken cancellationToken = default) =>
        HasActiveRoleAsync(userId, RoleNames.Board, cancellationToken);

    public Task<bool> IsUserTeamsAdminAsync(Guid userId, CancellationToken cancellationToken = default) =>
        HasActiveRoleAsync(userId, TeamsRoles.TeamsAdmin, cancellationToken);

    public async Task<bool> HasActiveRoleAsync(Guid userId, string roleName, CancellationToken cancellationToken = default) =>
        (await ForUserAsync(userId, cancellationToken)).Has(roleName);

    public async Task<bool> HasAnyActiveAssignmentAsync(Guid userId, CancellationToken cancellationToken = default) =>
        (await ForUserAsync(userId, cancellationToken)).Roles.Count > 0;

    public async Task<IReadOnlyList<Guid>> GetUserIdsWithActiveAssignmentsAsync(CancellationToken cancellationToken = default)
    {
        await HeldAsync(cancellationToken);
        return [.. AsReadOnlyDictionary.Keys];
    }

    public Task<int> RevokeAllActiveAsync(Guid userId, CancellationToken ct = default) =>
        MutateAsync(inner => inner.RevokeAllActiveAsync(userId, ct), static count => count > 0);

    public async Task<IReadOnlyList<Guid>> GetActiveUserIdsInRoleAsync(string roleName, CancellationToken ct = default)
    {
        await HeldAsync(ct);
        return [.. AsReadOnlyDictionary.Where(pair => pair.Value.Has(roleName)).Select(pair => pair.Key)];
    }

    public async Task<IReadOnlyList<SystemRoleSnapshot>> GetActiveForUserAsync(Guid userId, CancellationToken ct = default) =>
        (await ForUserAsync(userId, ct)).Roles;

    public async Task<IReadOnlyList<SystemRolePermissionRow>> GetRolePermissionsAsync(CancellationToken ct = default) =>
        (await _rolePermissions.GetAsync(RolePermissionsKey, ct))!;

    public async Task<bool> SetRolePermissionsAsync(
        string roleName, IReadOnlyCollection<string> permissionKeys, CancellationToken ct = default)
    {
        try
        {
            return await WithInnerAsync(inner => inner.SetRolePermissionsAsync(roleName, permissionKeys, ct));
        }
        finally
        {
            _rolePermissions.Clear();
        }
    }

    /// <summary>One system-wide holding per active role, of each person, that carries keys.</summary>
    public async Task<IReadOnlyList<Holding>> GetHoldingsAsync(CancellationToken ct = default)
    {
        var keysByRole = (await GetRolePermissionsAsync(ct))
            .GroupBy(p => p.RoleName, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<string>)[.. g.Select(p => p.PermissionKey)],
                StringComparer.Ordinal);
        if (keysByRole.Count == 0)
            return [];

        await HeldAsync(ct);
        return [.. AsReadOnlyDictionary
            .SelectMany(pair => pair.Value.Roles
                .Where(role => keysByRole.ContainsKey(role.RoleName))
                .Select(role => new Holding(
                    pair.Key, Owner: null, IsCoordinator: false, keysByRole[role.RoleName],
                    $"System role: {role.RoleName}")))];
    }

    /// <summary>Rows carry canonical role names, so callers pass a role's current name.</summary>
    private async Task<HeldRoles> ForUserAsync(Guid userId, CancellationToken ct)
    {
        await HeldAsync(ct);
        return TryGet(userId, out var held) ? held : HeldRoles.None;
    }

    private async Task<ICollection<HeldRoles>> HeldAsync(CancellationToken ct)
    {
        await EnsureWarmedAsync(ct);
        if (_nextChange is { } next && next <= _clock.GetCurrentInstant())
        {
            Clear();
            await EnsureWarmedAsync(ct);
        }

        return Values;
    }

    private async Task<TResult> MutateAsync<TResult>(
        Func<ISystemRoleManagement, Task<TResult>> action, Func<TResult, bool> changed)
    {
        var invalidate = true;
        try
        {
            var result = await WithInnerAsync(action);
            invalidate = changed(result);
            return result;
        }
        finally
        {
            if (invalidate) Clear();
        }
    }

    private async Task<TResult> WithInnerAsync<TResult>(Func<ISystemRoleManagement, Task<TResult>> action)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var inner = scope.ServiceProvider
            .GetRequiredKeyedService<ISystemRoleManagement>(InnerServiceKey);
        return await action(inner);
    }

    private sealed class RolePermissionCache(
        Func<CancellationToken, Task<IReadOnlyList<SystemRolePermissionRow>>> load,
        ILogger logger)
        : TrackedCache<byte, IReadOnlyList<SystemRolePermissionRow>>("Auth.SystemRolePermissions", warmOnStartup: false, logger)
    {
        protected override async ValueTask<IReadOnlyList<SystemRolePermissionRow>?> LoadRowAsync(
            byte key, CancellationToken ct) =>
            await load(ct);
    }
}
