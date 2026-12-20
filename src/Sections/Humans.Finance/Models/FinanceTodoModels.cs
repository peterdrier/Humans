using NodaTime;

namespace Humans.Finance.Models;

internal enum FinanceTodoKind
{
    PleoEntries,
    CampsReadyToInvoice,
    CampsNotReady,
    CampsOweUs,
    CampRefunds,
    UnpaidBills,
    SuppliersInDebit,
    BankLines,
    MembersWeOwe,
    MembersOweUs,
}

/// <summary>The green marks on /Finance/ToDo: an account that ties, a kind with nothing open.</summary>
internal enum FinanceTodoMark { Ties, Done }

/// <summary>/Finance/ToDo: what is still open before <paramref name="Year"/>'s books close. A kind missing from
/// <paramref name="Groups"/> could not be read and is named in <paramref name="NotShown"/>.</summary>
internal sealed record FinanceTodoVm(
    int Year,
    LocalDate Today,
    Instant? LedgerSyncedAt,
    FinanceLedgerCardsVm? Ledger,
    IReadOnlyList<FinanceTodoAccountVm> Accounts,
    IReadOnlyList<FinanceTodoGroup> Groups,
    IReadOnlyList<string> NotShown)
{
    /// <summary>Unsigned, over the accounts whose source balance is known.</summary>
    public decimal Difference => Accounts.Sum(a => Math.Abs(a.Account.Difference ?? 0m));

    public int OpenCount => Groups.Sum(g => g.Count);

    /// <summary>Whole days from the row's date to today; null when the row has no date.</summary>
    public int? AgeDays(FinanceTodoRow row) =>
        row.Date is { } date ? Period.Between(date, Today, PeriodUnits.Days).Days : null;

    public bool AllDone => Ledger is not null && NotShown.Count == 0 && OpenCount == 0
                           && Accounts.All(a => a.Account.Difference is null or 0m);

    /// <summary>The Open items table's rows: each kind's rows, then its "more" line; a done kind is one line with
    /// no row.</summary>
    public IReadOnlyList<FinanceTodoLine> Lines =>
    [
        .. Groups.SelectMany(g => g.Count == 0
            ? [new FinanceTodoLine(g, null)]
            : g.Rows.Select(r => new FinanceTodoLine(g, r))
                .Concat(g.More > 0 ? [new FinanceTodoLine(g, null)] : [])),
    ];
}

/// <summary>A Cash on hand account. <paramref name="OpenItems"/> names what explains its difference on this page or
/// where to look, null when nothing does.</summary>
internal sealed record FinanceTodoAccountVm(FinanceAccountLineVm Account, string? OpenItems, string? OpenItemsUrl)
{
    public bool Ties => Account.Difference == 0m && OpenItems is null;
}

/// <summary>One kind of open item. <paramref name="Rows"/> are the largest by absolute amount; <paramref name="Count"/>
/// and <paramref name="Total"/> cover them all.</summary>
internal sealed record FinanceTodoGroup(
    FinanceTodoKind Kind, string Name, string UnitOne, string Units, string FixIn, string FixUrl,
    int Count, decimal Total, IReadOnlyList<FinanceTodoRow> Rows)
{
    public int More => Count - Rows.Count;
    public decimal MoreAmount => Total - Rows.Sum(r => r.Amount);
    public string Anchor => "todo-" + Kind;

    /// <summary>"1 bill", "3 bills".</summary>
    public string Counted(int count) =>
        count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + (count == 1 ? UnitOne : Units);
}

/// <summary>One open item. <paramref name="Member"/> is set on a member's row, which shows the member instead of
/// <paramref name="Item"/>. <paramref name="External"/> marks an <paramref name="ItemUrl"/> into Holded.</summary>
internal sealed record FinanceTodoRow(
    FinanceTodoKind Kind, string Item, string? ItemUrl, string? Note, LocalDate? Date, decimal Amount, string FixIn,
    Guid? Member = null, bool External = false);

/// <summary>A row of the Open items table. <paramref name="Row"/> is null on a done kind's line and on the line
/// that counts the rows not shown.</summary>
internal sealed record FinanceTodoLine(FinanceTodoGroup Group, FinanceTodoRow? Row);

/// <summary>A camp order as Store reports it. <paramref name="Owed"/> is positive while the camp owes us, negative
/// while we owe the camp. <paramref name="Refusal"/> is why issuing the invoice would refuse, null when it would
/// not.</summary>
internal sealed record FinanceTodoCampOrder(
    string CampName, Guid OrderId, decimal Total, decimal Owed, string? Refusal, bool IsOpen, LocalDate? Date);

/// <summary>What /Finance/ToDo reads. <paramref name="CreditorsUnavailable"/> and <paramref name="CampsUnavailable"/>
/// say why that source could not be read.</summary>
internal sealed record FinanceTodoSources(
    FinanceLedgerCardsVm? Ledger,
    PleoReconcileVm Pleo,
    SupplierReconVm Suppliers,
    IReadOnlyList<Contracts.CreditorAccountRow> Creditors,
    string? CreditorsUnavailable,
    IReadOnlyList<FinanceTodoCampOrder> Camps,
    string? CampsUnavailable);
