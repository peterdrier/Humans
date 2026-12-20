using System.Globalization;
using Humans.Base.Extensions;
using Humans.Finance.Contracts;
using Humans.Finance.Models;
using Humans.Store.Contracts;
using NodaTime;

namespace Humans.Finance.Services;

/// <summary>
/// Pure over the pages' own reads, so a test seeds it directly. Sorts each open item into one kind, so a kind's total
/// means one thing: what we owe and what is owed to us never share a kind, and no money is listed twice except a bill
/// and the unlinked bank line that pays it. A kind whose source could not be read is left out, never shown as done.
/// </summary>
internal static class FinanceTodo
{
    internal const int RowsShown = 10;

    private const string PleoUrl = "/Finance/Pleo";
    private const string StoreUrl = "/Store";
    private const string CreditorsUrl = "/Finance/Creditors";

    internal static FinanceTodoVm Build(int year, LocalDate today, DateTimeZone zone, FinanceTodoSources s)
    {
        var reconUrl = SupplierReconUrl(year);
        var notShown = new List<string>();
        var kinds = new List<FinanceTodoKind>();
        var rows = new List<FinanceTodoRow>();
        void Read(string what, string? unavailable, FinanceTodoKind[] covers, Func<IEnumerable<FinanceTodoRow>> read)
        {
            if (unavailable is not null)
            {
                notShown.Add($"{what}: {unavailable.TrimEnd('.')}.");
                return;
            }
            kinds.AddRange(covers);
            rows.AddRange(read());
        }

        var noLedger = s.Pleo.LedgerSyncedAt is null ? "The Holded ledger mirror has never synced" : null;
        Read("Pleo entries", noLedger ?? (s.Pleo.Wallet is null ? "Pleo has not been swept yet" : null),
            [FinanceTodoKind.PleoEntries], () => PleoRows(s.Pleo.View.Spend));
        Read("Store camps", s.CampsUnavailable,
            [FinanceTodoKind.CampsReadyToInvoice, FinanceTodoKind.CampsNotReady, FinanceTodoKind.CampsOweUs, FinanceTodoKind.CampRefunds],
            () => CampRows(s.Camps, zone));
        Read("Supplier bills", s.Suppliers.DocsSyncedAt is null ? "Holded's purchase documents have not been mirrored yet" : null,
            [FinanceTodoKind.UnpaidBills], () => BillRows(s.Suppliers.Docs, s.Suppliers.BankLines));
        Read("Bank lines", s.Suppliers.FeedUnavailable,
            [FinanceTodoKind.BankLines], () => BankLineRows(s.Suppliers.BankLines, reconUrl));
        Read("Creditor accounts", s.CreditorsUnavailable ?? noLedger,
            [FinanceTodoKind.SuppliersInDebit, FinanceTodoKind.MembersWeOwe, FinanceTodoKind.MembersOweUs],
            () => CreditorRows(s.Creditors));

        var groups = Groups(rows, kinds, year);
        return new FinanceTodoVm(year, today, zone, s.Pleo.LedgerSyncedAt, s.Ledger, Accounts(s.Ledger, groups), groups,
            notShown, s.ManualItems, Chart(s.Days, year, today, Difference(s.Ledger)));
    }

    /// <summary>Sum of |source − Holded| over the cash accounts whose source balance is known; null when none is.</summary>
    internal static decimal? Difference(FinanceLedgerCardsVm? ledger)
    {
        var known = ledger?.CashAccounts.Where(a => a.Difference is not null).ToList() ?? [];
        return known.Count == 0 ? null : known.Sum(a => Math.Abs(a.Difference!.Value));
    }

    /// <summary>The stored days by date. In the current year today's <paramref name="live"/> difference is the last
    /// point, in place of the day's stored one.</summary>
    internal static List<DailyAccountDifferenceVm> Chart(
        IEnumerable<DailyAccountDifferenceVm> days, int year, LocalDate today, decimal? live)
    {
        var stored = days.OrderBy(d => d.Date).ToList();
        if (live is not { } now || year != today.Year) return stored;
        return [.. stored.Where(d => d.Date != today), new DailyAccountDifferenceVm(today, now)];
    }

    /// <summary>Spend is shown positive and a refund negative, so the total compares with the Pleo account's
    /// difference.</summary>
    internal static IEnumerable<FinanceTodoRow> PleoRows(IEnumerable<PleoSpendRow> spend) =>
        spend.Where(r => r.State != PleoSpendState.Booked)
            .Select(r => new FinanceTodoRow(FinanceTodoKind.PleoEntries,
                string.IsNullOrWhiteSpace(r.Entry.MerchantName) ? r.Entry.Id : r.Entry.MerchantName, PleoUrl,
                PleoState(r.State), r.Date, -r.Amount, "Pleo reconcile"));

    private static string PleoState(PleoSpendState state) => state switch
    {
        PleoSpendState.Ready => "Ready to book",
        PleoSpendState.NoCategory => "No category",
        PleoSpendState.NotMapped => "Category not mapped",
        PleoSpendState.NoAmount => "No amount",
        PleoSpendState.Unfinished => "Booking unfinished",
        _ => "Check in Holded",
    };

    /// <summary>Open orders only. <see cref="AccountingCampInvoicingDto.BalanceEur"/> is positive while the camp owes
    /// us and negative while we owe it a refund; only a settled order is ready to invoice, or not when issuing would
    /// refuse.</summary>
    internal static IEnumerable<FinanceTodoRow> CampRows(IEnumerable<AccountingCampInvoicingDto> orders, DateTimeZone zone) =>
        orders.Where(o => o.State == OrderState.Open).Select(o =>
        {
            var (kind, amount) = o.BalanceEur switch
            {
                > 0m => (FinanceTodoKind.CampsOweUs, o.BalanceEur),
                < 0m => (FinanceTodoKind.CampRefunds, -o.BalanceEur),
                _ => (o.IssueRefusal is null ? FinanceTodoKind.CampsReadyToInvoice : FinanceTodoKind.CampsNotReady, o.TotalEur),
            };
            return new FinanceTodoRow(kind, o.CampName, $"/Store/Order/{o.OrderId}",
                kind == FinanceTodoKind.CampsNotReady ? o.IssueRefusal : null, o.CreatedAt.InZone(zone).Date, amount,
                "Store order");
        });

    /// <summary>Unpaid and part-paid bills of any year, at what is still owed.</summary>
    internal static IEnumerable<FinanceTodoRow> BillRows(
        IEnumerable<SupplierDocVm> docs, IEnumerable<SupplierBankLine> bankLines)
    {
        var matchedOn = bankLines.SelectMany(l => l.Candidates.Select(d => (d.Id, l.Date)))
            .ToLookup(m => m.Id, m => m.Date, StringComparer.Ordinal);
        return docs.Where(d => d.Payment is SupplierDocPayment.Unpaid or SupplierDocPayment.PartlyPaid)
            .Select(d => new FinanceTodoRow(FinanceTodoKind.UnpaidBills, $"{d.ContactName} {d.DocNumber}", d.HoldedUrl,
                matchedOn[d.Id].Any()
                    ? $"Matches bank line {string.Join(", ", matchedOn[d.Id].Order().Select(day => day.ToDate()))}, not linked"
                    : null,
                d.Date, d.PaymentsPending!.Value, "Supplier recon", External: true));
    }

    /// <summary>Signed as the bank reads it: negative is money out.</summary>
    internal static IEnumerable<FinanceTodoRow> BankLineRows(IEnumerable<SupplierBankLine> lines, string reconUrl) =>
        lines.Select(l =>
        {
            var (fixIn, url, note) = l.Kind switch
            {
                SupplierBankLineKind.SepaPayout => ("SEPA payouts", "/Finance/Sepa", null),
                SupplierBankLineKind.PleoTopUp => ("Pleo reconcile", PleoUrl, null),
                _ => ("Supplier recon", reconUrl, l.Candidates.Count switch
                {
                    0 => "No record in Humans",
                    1 => $"Matches supplier bill {(-l.Amount).ToEuro()}, not linked",
                    var n => $"Matches {n.ToString(CultureInfo.InvariantCulture)} supplier bills of {(-l.Amount).ToEuro()}, not linked",
                }),
            };
            return new FinanceTodoRow(FinanceTodoKind.BankLines,
                string.IsNullOrWhiteSpace(l.Description) ? l.Date.ToDate() : l.Description, url, note, l.Date, l.Amount, fixIn);
        });

    /// <summary>A member's row shows the member, never the account's name, which is their legal name.
    /// <see cref="CreditorAccountRow.Balance"/> is Σdebit − Σcredit, so positive is owed to us.</summary>
    internal static IEnumerable<FinanceTodoRow> CreditorRows(IEnumerable<CreditorAccountRow> accounts)
    {
        foreach (var a in accounts)
        {
            var number = a.SupplierAccountNum.ToString(CultureInfo.InvariantCulture);
            var url = $"{CreditorsUrl}/{number}";
            if (a.Bindings.Count == 0)
            {
                if (a.Balance is > 0m and var debit)
                    yield return new FinanceTodoRow(FinanceTodoKind.SuppliersInDebit,
                        string.IsNullOrWhiteSpace(a.Name) ? number : a.Name, url, null, null, debit, "Creditors");
                continue;
            }
            var member = a.Bindings[0].UserId;
            if (a.OwedToMember > 0m)
                yield return new FinanceTodoRow(FinanceTodoKind.MembersWeOwe, number, url,
                    a.PendingPayoutFileName is { } file ? $"In SEPA file {file}" : a.NotPayableReason,
                    null, a.OwedToMember, "Creditors", member);
            else if (a.Balance is > 0m and var owed)
                yield return new FinanceTodoRow(FinanceTodoKind.MembersOweUs, number, url, null, null, owed, "Creditors",
                    member);
        }
    }

    /// <summary>One group per kind read, empty ones included as done. Largest total first, done kinds last.</summary>
    internal static List<FinanceTodoGroup> Groups(
        IReadOnlyList<FinanceTodoRow> rows, IEnumerable<FinanceTodoKind> kinds, int year) =>
        [.. kinds.Distinct().Select(kind =>
            {
                var mine = rows.Where(r => r.Kind == kind)
                    .OrderByDescending(r => Math.Abs(r.Amount)).ThenBy(r => r.Date).ToList();
                var (name, one, many, fixIn, url) = Describe(kind, year);
                return new FinanceTodoGroup(kind, name, one, many, fixIn, url,
                    mine.Count, mine.Sum(r => r.Amount), [.. mine.Take(RowsShown)]);
            })
            .OrderBy(g => g.Count == 0).ThenByDescending(g => Math.Abs(g.Total)).ThenBy(g => g.Kind)];

    private static (string Name, string One, string Many, string FixIn, string Url) Describe(FinanceTodoKind kind, int year) =>
        kind switch
        {
            FinanceTodoKind.PleoEntries => ("Pleo entries to book", "entry", "entries", "Pleo reconcile", PleoUrl),
            FinanceTodoKind.CampsReadyToInvoice => ("Store camps ready to invoice", "camp", "camps", "Store order", StoreUrl),
            FinanceTodoKind.CampsNotReady => ("Store camps not ready to invoice", "camp", "camps", "Store order", StoreUrl),
            FinanceTodoKind.CampsOweUs => ("Camps that owe us", "camp", "camps", "Store order", StoreUrl),
            FinanceTodoKind.CampRefunds => ("Camp refunds owed", "camp", "camps", "Store order", StoreUrl),
            FinanceTodoKind.UnpaidBills => ("Unpaid supplier bills", "bill", "bills", "Supplier recon", SupplierReconUrl(year)),
            FinanceTodoKind.SuppliersInDebit => ("Supplier accounts in debit", "account", "accounts", "Creditors", CreditorsUrl),
            FinanceTodoKind.BankLines => ("Bank lines to reconcile", "line", "lines", "Supplier recon", SupplierReconUrl(year)),
            FinanceTodoKind.MembersWeOwe => ("Members we owe", "member", "members", "Creditors", CreditorsUrl),
            _ => ("Members who owe us", "member", "members", "Creditors", CreditorsUrl),
        };

    private static string SupplierReconUrl(int year) =>
        $"/Finance/SupplierRecon?year={year.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>The Cash on hand rows, each pointed at the kind on this page that explains its difference.</summary>
    internal static List<FinanceTodoAccountVm> Accounts(FinanceLedgerCardsVm? ledger, IReadOnlyList<FinanceTodoGroup> groups)
    {
        if (ledger is null) return [];
        FinanceTodoGroup? Open(FinanceTodoKind kind) => groups.FirstOrDefault(g => g.Kind == kind && g.Count > 0);
        return [.. ledger.CashAccounts.Select(a =>
        {
            if (a.AccountNum == PleoBooking.PleoTreasury && Open(FinanceTodoKind.PleoEntries) is { } pleo)
                return new FinanceTodoAccountVm(a, pleo.Count == 1 ? "1 Pleo entry" : $"{pleo.Count} Pleo entries", "#" + pleo.Anchor);
            if (a.BankFeed is not null && Open(FinanceTodoKind.BankLines) is { } bank)
                return new FinanceTodoAccountVm(a, bank.Count == 1 ? "1 bank line" : $"{bank.Count} bank lines", "#" + bank.Anchor);
            if (ledger.Stripe.Contains(a) && a.Difference is { } d && d != 0m)
                return new FinanceTodoAccountVm(a, "Stripe recon", "/Finance/StripeRecon");
            return new FinanceTodoAccountVm(a, null, null);
        })];
    }
}
