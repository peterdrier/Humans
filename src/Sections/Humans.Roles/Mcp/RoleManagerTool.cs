using System.ComponentModel;
using System.Globalization;
using System.Text.Json.Serialization;
using Humans.Base.Extensions;
using Humans.Roles.Authorization;
using Humans.Roles.Contracts;
using Humans.Roles.Models;
using Humans.Roles.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Humans.Roles.Mcp;

internal enum RoleManageAction
{
    [JsonStringEnumMemberName("add")] Add,
    [JsonStringEnumMemberName("edit")] Edit,
}

[McpServerToolType]
[Authorize(Policy = RolesManagerPolicy.Name)]
internal sealed class RoleManagerTool(IRoleManagementService roles, IUserService users)
{
    [McpServerTool(Name = "role_manage", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Add hidden by default with owner/name. Edit by id. Omitted keeps, empty clears. No grants or assignments.")]
    public async Task<RoleMcpView> ManageAsync(
        RequestContext<CallToolRequestParams> context,
        RoleManageAction action,
        Guid? id = null,
        [Description("Key or id; add only.")] string? owner = null,
        string kind = "Team",
        string? name = null,
        string? description = null,
        int? slots = null,
        [Description("Slot order.")] SlotPriority[]? priorities = null,
        [Description("Annual; empty clears.")] string? hours = null,
        RolePeriod? period = null,
        bool? hidden = null,
        CancellationToken ct = default)
    {
        var actor = context.User?.GetUserId() ?? throw new McpException("Sign in required.");
        var owners = await roles.GetManagedOwnersAsync(actor, ct);
        RoleInfo? current = null;
        OwnerView found;
        switch (action)
        {
            case RoleManageAction.Add:
                if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(name) || id is not null)
                    throw new McpException("Add needs owner and name, without id.");
                found = owners.FirstOrDefault(o => string.Equals(o.Owner.Kind, kind, StringComparison.OrdinalIgnoreCase)
                    && (string.Equals(o.Key, owner, StringComparison.OrdinalIgnoreCase)
                        || (Guid.TryParse(owner, out var ownerId) && o.Owner.Id == ownerId)))
                    ?? throw new McpException("No such owner.");
                break;
            case RoleManageAction.Edit:
                if (id is null || owner is not null)
                    throw new McpException("Edit needs id, without owner.");
                if (name == null && description == null && slots == null && priorities == null && hours == null && period == null && hidden == null)
                    throw new McpException("Supply at least one field to edit.");
                current = (await roles.GetRolesAsync(ct)).FirstOrDefault(r => r.Id == id && owners.Any(o => o.Owner == r.Owner))
                    ?? throw new McpException("No such role.");
                found = owners.FirstOrDefault(o => o.Owner == current.Owner) ?? throw new McpException("No such owner.");
                break;
            default:
                throw new McpException("Unknown action.");
        }
        var input = current is null ? new RoleForm().ToInput() : RoleForm.From(current).ToInput();
        input = input with
        {
            Name = name ?? input.Name,
            Description = description ?? input.Description,
            SlotCount = slots ?? input.SlotCount,
            Priorities = priorities ?? input.Priorities,
            EstimatedHours = hours is null ? input.EstimatedHours : ParseHours(hours),
            Period = period ?? input.Period,
            IsPublic = !hidden ?? current?.IsPublic ?? false,
        };
        var result = current is null
            ? await roles.CreateAsync(found.Owner, input, actor, ct)
            : await roles.UpdateAsync(current.Id, input, actor, ct);
        if (!result.Succeeded) throw new McpException(result.Refusal!);
        return await RoleMcpView.CreateAsync(result.Role!, found, canManage: true, users, ct);
    }

    private static int? ParseHours(string text) =>
        text.Length == 0 ? null
            : int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value : throw new McpException("Hours must be a whole number or empty.");
}