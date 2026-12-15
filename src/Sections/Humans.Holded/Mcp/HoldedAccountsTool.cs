using System.ComponentModel;
using System.Globalization;
using Humans.Finance.Contracts;
using Humans.Holded.Models;
using Humans.Holded.Services;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Humans.Holded.Mcp;

/// <summary>
/// The balances <c>/Holded/Accounts</c> shows, so the finance agent reads any account without Holded access. Read
/// only; it never calls Holded.
/// </summary>
[McpServerToolType]
[Authorize(Policy = FinancePolicies.Read)]
internal sealed class HoldedAccountsTool(IHoldedAdminService holded)
{
    [McpServerTool(Name = "holded_accounts", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Holded account balances from the mirror, association's view (+ money in). With account, archived and empty accounts show too. Freshness: holded_sync.")]
    public async Task<HoldedAccountsView> ListAsync(
        [Description("Account number or its leading digits, e.g. 572.")] string? account = null,
        [Description("Only accounts where the mirror disagrees with Holded.")] bool mismatched = false,
        CancellationToken ct = default)
    {
        if (account is not null && (account.Length == 0 || !account.All(char.IsAsciiDigit)))
            throw new McpException("account must be digits, e.g. 572 or 44100003.");

        var page = await holded.GetAccountsPageAsync(
            new HoldedAccountsFilter(ShowArchived: account is not null, ShowEmpty: account is not null, Mismatched: mismatched), ct);
        var rows = page.Groups.SelectMany(g => g.Accounts)
            .Where(r => account is null || Number(r).StartsWith(account, StringComparison.Ordinal))
            .OrderBy(r => r.Number)
            .ToList();
        if (account is not null && rows.Count == 0)
            throw new McpException($"No account starts with {account}.");

        return new HoldedAccountsView(
            page.HiddenArchived,
            page.HiddenEmpty,
            [
                .. rows.Select(r => new HoldedAccountBalance(
                    Number(r),
                    r.EnglishName ?? (r.Name is "" ? null : r.Name),
                    Money(r.HoldedBalance),
                    r.LocalBalance is { } mirror ? Money(mirror) : null,
                    r.LocalLineCount,
                    r.Reconciled,
                    r.Archived)),
                new HoldedAccountBalance(
                    "TOTAL",
                    null,
                    Money(rows.Sum(r => r.HoldedBalance)),
                    Money(rows.Sum(r => r.LocalBalance ?? 0m)),
                    rows.Sum(r => r.LocalLineCount),
                    rows.All(r => r.Reconciled),
                    false),
            ]);
    }

    private static string Number(HoldedAccountRow row) => row.Number.ToString(CultureInfo.InvariantCulture);

    private static string Money(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);
}

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record HoldedAccountsView(int HiddenArchived, int HiddenEmpty, IReadOnlyList<HoldedAccountBalance> Accounts);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record HoldedAccountBalance(
    string Account, string? Name, string Holded, string? Mirror, int Lines, bool Ok, bool Archived);
