using Humans.Permissions.Contracts;

namespace Humans.Permissions.Services;

/// <summary>
/// The verb ladder. A key is <c>&lt;Noun&gt;.&lt;Verb&gt;</c>, and on one noun <c>Manage</c> includes <c>View</c>:
/// whoever holds <c>Surveys.Manage</c> somewhere holds <c>Surveys.View</c> there too. <c>Admin</c> includes nothing
/// yet; its place on the ladder comes with the first key that uses it.
/// </summary>
internal sealed class PermissionLadder(IEnumerable<Permission> permissions)
{
    private const string View = ".View";
    private const string Manage = ".Manage";

    private readonly Dictionary<string, Permission> _byKey = permissions.ToDictionary(p => p.Key, StringComparer.Ordinal);

    /// <summary>The permissions whose holding answers for this one: itself, then the higher verb on its noun.</summary>
    public IReadOnlyList<Permission> Satisfying(Permission permission) =>
        permission.Key.EndsWith(View, StringComparison.Ordinal)
        && _byKey.TryGetValue(permission.Key[..^View.Length] + Manage, out var manage)
            ? [permission, manage]
            : [permission];
}
