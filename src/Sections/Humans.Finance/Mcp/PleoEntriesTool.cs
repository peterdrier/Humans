using System.ComponentModel;
using Humans.Base.Extensions;
using Humans.Base.Interfaces;
using Humans.Finance.Contracts;
using Humans.Finance.Models;
using Humans.Finance.Services;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using NodaTime;
using static Humans.Finance.Mcp.FinanceTool;

namespace Humans.Finance.Mcp;

/// <summary>
/// What <c>/Finance/Pleo</c> shows, one row per settled Pleo entry, and how far the wallet is from Holded's 57200003.
/// Read only, from the mirrors; booking stays on the page. Finance stores no Holded payment id and no per-entry failed
/// state, so <c>Error</c> is only the current or last run's, kept in memory.
/// </summary>
[McpServerToolType]
[Authorize(Policy = FinancePolicies.Read)]
internal sealed class PleoEntriesTool(PleoBooking booking, IClock clock, IOrgTimeZone orgTimeZone)
{
    internal const string StatusError = "status must be booked, not_booked or top_up.";

    private const string TopUp = "TopUp";

    [McpServerTool(Name = "pleo_entries", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Pleo entries of a year against Holded, oldest first. Header: wallet vs Holded 57200003, all-time. EUR, signed.")]
    public async Task<PleoEntriesView> ListAsync(
        [Description("Org-zone year. Default this year.")] int? year = null,
        [Description("booked, not_booked or top_up. Default all.")] string? status = null,
        CancellationToken ct = default)
    {
        var keep = Filter(status);
        var shown = year ?? clock.GetCurrentInstant().InZone(orgTimeZone.Zone).Year;
        var vm = await booking.GetReconcileAsync(ct);
        var errors = (vm.Run?.Lines ?? [])
            .Where(l => l.Error is not null)
            .GroupBy(l => l.PleoId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => Masked(g.Last().Error!), StringComparer.Ordinal);

        var spend = vm.View.Spend
            .Where(r => r.Date.Year == shown && keep(r.State == PleoSpendState.Booked ? "booked" : "not_booked"))
            .ToList();
        var topUps = vm.View.TopUps.Where(t => t.Date.Year == shown && keep("top_up")).ToList();
        var rows = spend
            .Select(r => new PleoEntryRow(
                r.Entry.Id, r.Date.ToInvariantDate(), MaskedOrNull(r.Entry.MerchantName),
                r.Entry.AmountEur is { } a ? Money(a) : null, r.Entry.Family, r.Entry.CategoryId, r.Entry.HoldedCode,
                r.Entry.ReceiptIds?.Count ?? 0, r.State.ToString(), r.Purchase?.DocumentId, null,
                errors.GetValueOrDefault(r.Entry.Id)))
            .Concat(topUps.Select(t => new PleoEntryRow(
                t.PleoId, t.Date.ToInvariantDate(), null, Money(t.Amount), "WALLET", null, null, null, TopUp,
                null, t.HoldedEntry, errors.GetValueOrDefault(t.PleoId))))
            .OrderBy(r => r.Date, StringComparer.Ordinal)
            .ThenBy(r => r.Id, StringComparer.Ordinal)
            .ToList();
        rows.Add(new PleoEntryRow(
            Total, null, null, Money(spend.Sum(r => r.Amount) + topUps.Sum(t => t.Amount)),
            null, null, null, null, null, null, null, null));

        var notBooked = vm.View.Spend.Where(r => r.State != PleoSpendState.Booked).Sum(r => r.Amount)
                        + vm.View.TopUps.Where(t => t.HoldedEntry is null).Sum(t => t.Amount);
        return new PleoEntriesView(
            shown,
            vm.Wallet is { } w ? Money(w.CurrentEur) : null, vm.Wallet?.SyncedAt.ToIso8601(),
            Money(vm.Holded), vm.LedgerSyncedAt?.ToIso8601(),
            Money(notBooked),
            vm.Difference is { } difference ? Money(difference) : null,
            vm.Difference is { } gap ? Money(gap - notBooked) : null,
            vm.NotConfigured,
            rows);
    }

    /// <summary>Which status filter values a row may carry; throws on an unknown filter.</summary>
    private static Func<string, bool> Filter(string? status) => status?.ToLowerInvariant() switch
    {
        null => _ => true,
        "booked" or "not_booked" or "top_up" => value => string.Equals(value, status, StringComparison.OrdinalIgnoreCase),
        _ => throw new McpException(StatusError),
    };
}

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record PleoEntriesView(
    int Year, string? Wallet, string? WalletSynced, string Holded, string? LedgerSynced, string NotBooked,
    string? Difference, string? Unexplained, string? NotConfigured, IReadOnlyList<PleoEntryRow> Entries);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record PleoEntryRow(
    string Id, string? Date, string? Merchant, string? Amount, string? Family, string? Category, string? Account,
    int? Receipts, string? Status, string? Purchase, int? LedgerEntry, string? Error);
