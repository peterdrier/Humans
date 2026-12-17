using Humans.Google.Contracts;
using Humans.Roles.Contracts;

namespace Humans.Roles.Services;

/// <summary>
/// A role's email group holds exactly its holders, through the same fan-out teams and workgroups use. A deleted role,
/// or one whose address is cleared, stops claiming, so Google leaves that group as it was.
/// </summary>
internal sealed class RoleGoogleGroupSource(IRoleService roles) : IGoogleGroupMembershipSource
{
    public async Task<Dictionary<string, Guid[]>> GetExpectedAsync(string? groupKey = null, CancellationToken ct = default)
    {
        var requestedKey = string.IsNullOrWhiteSpace(groupKey) ? null : groupKey.Trim();
        return (await roles.GetRolesAsync(ct))
            .Where(r => r.GoogleGroupEmail is not null
                && (requestedKey is null || string.Equals(r.GoogleGroupEmail, requestedKey, StringComparison.OrdinalIgnoreCase)))
            // Two roles on one address claim nothing, so neither role's holders land in the other's group.
            .GroupBy(r => r.GoogleGroupEmail!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single().Holders.Select(h => h.UserId).Distinct().ToArray(),
                StringComparer.OrdinalIgnoreCase);
    }
}
