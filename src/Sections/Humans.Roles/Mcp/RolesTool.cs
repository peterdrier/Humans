using System.ComponentModel;
using Humans.Base.Extensions;
using Humans.Roles.Contracts;
using Humans.Roles.Models;
using Humans.Roles.Services;
using Humans.Users.Contracts;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Humans.Roles.Mcp;

[McpServerToolType]
[Authorize]
internal sealed class RolesTool(IRoleManagementService roles, IUserService users)
{
    [McpServerTool(Name = "roles", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Visible roles, most needed first; id returns details and holders.")]
    public async Task<object> RolesAsync(
        RequestContext<CallToolRequestParams> context,
        Guid? id = null,
        [Description("Owner key or id.")] string? owner = null,
        string kind = "Team",
        bool openOnly = false,
        [Description("List owners you can manage.")] bool managed = false,
        CancellationToken ct = default)
    {
        var actor = context.User?.GetUserId() ?? throw new McpException("Sign in required.");
        if (managed)
        {
            if (owner != null || id != null || openOnly) throw new McpException("Use managed alone to list owners.");
            return (await roles.GetManagedOwnersAsync(actor, ct))
                .Select(o => new { o.Owner.Kind, o.Owner.Id, o.Key, o.Name }).ToArray();
        }
        var visible = await roles.GetVisibleRolesAsync(actor, ct);
        var owners = (await roles.GetOwnersAsync(ct)).ToDictionary(o => o.Owner);
        if (id is { } one)
        {
            var role = visible.FirstOrDefault(r => r.Id == one) ?? throw new McpException("No such role.");
            return await RoleMcpView.CreateAsync(role, owners[role.Owner], await roles.CanManageAsync(role.Owner, actor, ct), users, ct);
        }

        var managedOwners = (await roles.GetManagedOwnersAsync(actor, ct)).Select(o => o.Owner).ToHashSet();

        return visible
            .Where(r => owners.TryGetValue(r.Owner, out var o)
                && (owner is null || (string.Equals(o.Owner.Kind, kind, StringComparison.OrdinalIgnoreCase)
                    && (string.Equals(o.Key, owner, StringComparison.OrdinalIgnoreCase)
                        || (Guid.TryParse(owner, out var ownerId) && o.Owner.Id == ownerId))))
                && (!openOnly || r.SlotCount > r.Holders.Count))
            .OrderBy(r => new RoleRow(r, string.Empty).NeedRank)
            .ThenBy(r => owners[r.Owner].Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .Select(r => RoleMcpRow.From(r, owners[r.Owner], managedOwners.Contains(r.Owner)))
            .ToList();
    }
}

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal record RoleMcpRow(Guid Id, string Name, string Owner, int Slots, int Open,
    IReadOnlyList<string> Priorities, string Period, int? Hours, bool Hidden, bool Coordinator)
{
    public static RoleMcpRow From(RoleInfo role, OwnerView owner, bool canManage) => new(
        role.Id, role.Name, $"{owner.Owner.Kind}/{owner.Key}", role.SlotCount,
        role.SlotCount - role.Holders.Count, role.Priorities.Select(p => p.ToString()).ToList(),
        role.Period.ToString(), canManage ? role.EstimatedHours : null, !role.IsPublic, role.IsCoordinator);
}

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record RoleMcpView : RoleMcpRow
{
    private RoleMcpView(RoleMcpRow row) : base(row) { }

    public string? Description { get; init; }
    public string? CustomSlug { get; init; }
    public string? Email { get; init; }
    public string Url { get; init; } = string.Empty;
    public IReadOnlyList<RoleMcpHolder> Holders { get; init; } = [];

    public static async Task<RoleMcpView> CreateAsync(RoleInfo role, OwnerView owner, bool canManage, IUserService users, CancellationToken ct)
    {
        var people = await users.GetUserInfosAsync(role.Holders.Select(h => h.UserId), ct);
        return new RoleMcpView(From(role, owner, canManage))
        {
            Description = role.Description,
            CustomSlug = role.CustomSlug,
            Email = role.GoogleGroupEmail,
            Url = $"/Roles/{Uri.EscapeDataString(owner.Owner.Kind)}/{Uri.EscapeDataString(owner.Key)}/{Uri.EscapeDataString(role.CustomSlug ?? role.Slug)}",
            Holders = role.Holders.Select(h => new RoleMcpHolder(h.UserId, people.GetValueOrDefault(h.UserId)?.BurnerName, h.Slot + 1)).ToList(),
        };
    }
}

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record RoleMcpHolder(Guid Id, string? Name, int Slot);