using System.ComponentModel;
using Humans.Base.Extensions;
using Humans.Base.Helpers;
using Humans.Finance.Contracts;
using Humans.Holded.Services;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;

namespace Humans.Holded.Mcp;

/// <summary>
/// The sync table <c>/Holded</c> shows, so an agent knows how fresh the mirror is before trusting a balance. Read only;
/// it never calls Holded.
/// </summary>
[McpServerToolType]
[Authorize(Policy = FinancePolicies.Manage)]
internal sealed class HoldedSyncTool(IHoldedAdminService holded)
{
    [McpServerTool(Name = "holded_sync", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Each Holded mirror's last good sync (UTC), status, count and error, and how many accounts disagree with Holded.")]
    public async Task<HoldedSyncView> GetAsync(CancellationToken ct = default)
    {
        var summary = await holded.GetSummaryAsync(ct);
        return new HoldedSyncView(
            summary.IsConfigured,
            summary.MismatchCount,
            [.. summary.SyncStates.OrderBy(s => s.Kind, StringComparer.Ordinal).Select(s => new HoldedSyncRow(
                s.Kind, s.Status, s.LastSyncAt.ToIso8601(), s.LastCount,
                s.LastError is null ? null : IbanFormatter.MaskAllIn(s.LastError)))]);
    }
}

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record HoldedSyncView(bool Configured, int MismatchedAccounts, IReadOnlyList<HoldedSyncRow> Mirrors);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record HoldedSyncRow(string Mirror, string Status, string? LastSync, int Count, string? Error);
