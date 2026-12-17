using Humans.Google.Contracts;
using Humans.Roles.Contracts;

namespace Humans.Roles.Services;

/// <summary>
/// A role's email group holds exactly its holders, through the same fan-out teams and workgroups use. A deleted role,
/// or one whose address is cleared, stops claiming, so Google leaves that group as it was.
/// </summary>
internal sealed class RoleGoogleGroupSource(IRoleService roles, ILogger<RoleGoogleGroupSource> logger) : IGoogleGroupMembershipSource
{
    public async Task<Dictionary<string, Guid[]>> GetExpectedAsync(string? groupKey = null, CancellationToken ct = default)
    {
        var requestedKey = string.IsNullOrWhiteSpace(groupKey) ? null : groupKey.Trim();
        var byAddress = (await roles.GetRolesAsync(ct))
            .Where(r => r.GoogleGroupEmail is not null
                && (requestedKey is null || string.Equals(r.GoogleGroupEmail, requestedKey, StringComparison.OrdinalIgnoreCase)))
            .GroupBy(r => r.GoogleGroupEmail!, StringComparer.OrdinalIgnoreCase)
            .ToList();
        // Saving refuses a second role on one address. If a pair slips through, both still claim it, so a claim from
        // another section still shows as a collision and Google pauses the group instead of handing it over.
        foreach (var shared in byAddress.Where(g => g.Count() > 1))
            logger.LogError("Roles {RoleIds} share email group {GroupEmail}; its members are the holders of both",
                string.Join(", ", shared.Select(r => r.Id)), shared.Key);
        return byAddress.ToDictionary(g => g.Key, g => g.SelectMany(r => r.Holders).Select(h => h.UserId).Distinct().ToArray(),
                StringComparer.OrdinalIgnoreCase);
    }
}
