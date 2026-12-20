using System.ComponentModel;
using System.Globalization;
using Humans.Base.Extensions;
using Humans.Base.Helpers;
using Humans.Base.Interfaces;
using Humans.Users.Contracts;
using Humans.Finance.Contracts;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using NodaTime;

namespace Humans.Finance.Mcp;

/// <summary>
/// What <c>/Finance/Sepa</c>, <c>/Finance/ExpenseRecon</c> and a creditor statement show, for reconciling to Holded.
/// Read only, from the local mirrors; booking stays on the pages. Names are the pages': burner name and the Holded
/// contact's legal name, which the close matches against the bank; other contact details stay out. IBANs masked.
/// </summary>
[McpServerToolType]
[Authorize(Policy = FinancePolicies.Read)]
internal sealed class FinanceTool(IFinanceService finance, IUserService users, IClock clock, IOrgTimeZone orgTimeZone)
{
    internal const string Total = "TOTAL";

    private DateTimeZone Zone => orgTimeZone.Zone;

    [McpServerTool(Name = "sepa_transfers", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("SEPA payout transfers generated in a year, newest file first, with booking state. EUR, signed.")]
    public async Task<SepaTransfersView> SepaTransfersAsync(
        [Description("Org-zone year. Default this year.")] int? year = null,
        CancellationToken ct = default)
    {
        var shown = year ?? clock.GetCurrentInstant().InZone(Zone).Year;
        var (transfers, unavailable) = await finance.GetSepaTransfersAsync(ct);
        var rows = transfers
            .Where(t => t.GeneratedAt.InZone(Zone).Year == shown)
            .OrderByDescending(t => t.GeneratedAt)
            .ThenBy(t => t.FileName, StringComparer.Ordinal)
            .ThenBy(t => t.SupplierAccountNum)
            .ToList();
        var members = await users.GetUserInfosAsync(rows.Select(t => t.UserId), ct);
        return new SepaTransfersView(shown, unavailable,
        [
            .. rows.Select(t => new SepaTransferRow(
                t.FileName, Date(t.GeneratedAt), MaskedOrNull(members.GetValueOrDefault(t.UserId)?.BurnerName),
                Masked(t.CreditorName), t.SupplierAccountNum, t.IbanMasked,
                Money(t.Amount), Status(t), t.BookedAt is { } booked ? Date(booked) : null, t.HoldedPaymentRefs,
                t.HoldedBankMovementId, Reconciled(t), MaskedOrNull(t.NotBookableReason))),
            new SepaTransferRow(Total, null, null, null, null, null, Money(rows.Sum(t => t.Amount)),
                null, null, null, null, null, null),
        ]);
    }

    [McpServerTool(Name = "expense_recon", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Expense reports against the Holded ledger: problem lines, orphan purchases, members. EUR, signed.")]
    public async Task<ExpenseReconView> ExpenseReconAsync(
        [Description("Document year. Default the page's.")] int? year = null,
        CancellationToken ct = default)
    {
        var r = await finance.GetExpenseReconAsync(year, ct);
        var lines = r.Lines.Where(l => l.IsProblem)
            .OrderBy(l => l.Status).ThenByDescending(l => l.DocumentDate)
            .ToList();
        var orphans = r.Orphans.OrderByDescending(o => o.Date).ToList();
        var members = r.Members.OrderByDescending(m => m.IsWarning)
            .ThenBy(m => m.MemberName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var t = r.Totals;
        return new ExpenseReconView(
            r.Year, r.MirrorSyncedAt?.ToIso8601(), r.UnavailableReason, [.. r.Years.OrderDescending()],
            t.Reports, t.Lines, t.LedgerPurchases, t.ProblemLines, t.DuplicateLines, Money(t.ExcessAmount), t.Orphans,
            t.MembersOff,
            [
                .. lines.Select(l => new ExpenseProblemRow(
                    Masked(l.MemberName), l.ExpenseReportId, Masked(l.Description), Money(l.ExpectedAmount),
                    l.DocumentDate.ToInvariantDate(), l.Status.ToString(), l.PushState, l.LedgerAccountNum,
                    l.LedgerEntryNumber, Money(l.ExcessAmount))),
                new ExpenseProblemRow(Total, null, null, Money(lines.Sum(l => l.ExpectedAmount)), null, null, null,
                    null, null, Money(lines.Sum(l => l.ExcessAmount))),
            ],
            [
                .. orphans.Select(o => new ExpenseOrphanRow(
                    o.AccountNum, o.EntryNumber, o.Date.ToInvariantDate(), Masked(o.Description), Money(o.Amount),
                    o.Kind.ToString())),
                new ExpenseOrphanRow(null, null, Total, null, Money(orphans.Sum(o => o.Amount)), null),
            ],
            [
                .. members.Select(m => new ExpenseMemberRow(
                    Masked(m.MemberName), m.SupplierAccountNum, Money(m.LedgerBalance), Money(m.ExpensePurchases),
                    Money(m.SepaPaid), Money(m.UnclaimedPurchases), Money(m.OtherTotal), m.MissingLines,
                    m.Status.ToString(), m.IsWarning ? "yes" : null, m.OpenTransfers.Count)),
                new ExpenseMemberRow(Total, null, Money(members.Sum(m => m.LedgerBalance)),
                    Money(members.Sum(m => m.ExpensePurchases)), Money(members.Sum(m => m.SepaPaid)),
                    Money(members.Sum(m => m.UnclaimedPurchases)), Money(members.Sum(m => m.OtherTotal)),
                    null, null, null, null),
            ]);
    }

    [McpServerTool(Name = "creditor_ledger", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("One creditor account's Holded ledger lines, oldest first, with balance. EUR, signed.")]
    public async Task<CreditorLedgerView> CreditorLedgerAsync(
        [Description("Ledger account number.")] int account,
        [Description("Org-zone year of the lines. Default all.")] int? year = null,
        CancellationToken ct = default)
    {
        var ledger = await finance.GetCreditorLedgerAsync(account, ct) ?? throw new McpException("No such creditor account.");
        var lines = ledger.Lines.Where(l => year is null || l.Date.InZone(Zone).Year == year).ToList();
        var iban = IbanFormatter.Mask(ledger.Contact?.Iban);
        return new CreditorLedgerView(
            ledger.SupplierAccountNum, Money(ledger.Balance), Money(ledger.OwedToMember),
            MaskedOrNull(ledger.Contact?.Name), iban.Length == 0 ? null : iban, ledger.ContactUnavailableReason,
            [
                .. lines.Select(l => new CreditorLineRow(
                    Date(l.Date), l.EntryNumber, l.Line, Money(l.Debit), Money(l.Credit), Money(l.RunningBalance),
                    l.Type, MaskedOrNull(l.Description))),
                new CreditorLineRow(Total, null, null, Money(lines.Sum(l => l.Debit)), Money(lines.Sum(l => l.Credit)),
                    null, null, null),
            ]);
    }

    internal static string Money(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    internal static string Masked(string text) => IbanFormatter.MaskAllIn(text);

    internal static string? MaskedOrNull(string? text) => text is null ? null : IbanFormatter.MaskAllIn(text);

    private string Date(Instant at) => at.InZone(Zone).Date.ToInvariantDate();

    private static string Status(SepaPayoutTransferRow t) =>
        t.IsBooked ? "booked" : t.IsWithdrawn ? "withdrawn" : "open";

    private static string? Reconciled(SepaPayoutTransferRow t) =>
        t.ReconciledAt is not null ? "yes" : t.ReconcilePending ? "pending" : null;
}

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record SepaTransfersView(int Year, string? Unavailable, IReadOnlyList<SepaTransferRow> Transfers);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record SepaTransferRow(
    string File, string? Date, string? Member, string? Payee, int? Account, string? Iban, string Amount, string? Status,
    string? Booked, string? Payments, string? BankLine, string? Reconciled, string? Reason);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record ExpenseReconView(
    int? Year, string? MirrorSynced, string? Unavailable, IReadOnlyList<int> Years, int Reports, int Lines,
    int LedgerPurchases, int ProblemLineCount, int DuplicateLines, string Excess, int OrphanCount, int MembersOff,
    IReadOnlyList<ExpenseProblemRow> ProblemLines, IReadOnlyList<ExpenseOrphanRow> Orphans,
    IReadOnlyList<ExpenseMemberRow> Members);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record ExpenseProblemRow(
    string Member, Guid? Report, string? Description, string Expected, string? Date, string? Status, string? Push,
    int? Account, int? Entry, string Excess);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record ExpenseOrphanRow(
    int? Account, int? Entry, string Date, string? Description, string Amount, string? Kind);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record ExpenseMemberRow(
    string Member, int? Account, string Balance, string Purchases, string SepaPaid, string Unclaimed, string Other,
    int? MissingLines, string? Status, string? Warning, int? OpenTransfers);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record CreditorLedgerView(
    int Account, string Balance, string OwedToMember, string? Contact, string? Iban, string? ContactUnavailable,
    IReadOnlyList<CreditorLineRow> Lines);

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
internal sealed record CreditorLineRow(
    string Date, int? Entry, int? Line, string Debit, string Credit, string? Running, string? Type,
    string? Description);
