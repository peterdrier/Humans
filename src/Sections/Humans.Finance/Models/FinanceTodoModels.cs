using Humans.Store.Contracts;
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
/// <paramref name="Groups"/> could not be read and is named in <paramref name="NotShown"/>. <paramref name="Chart"/> is
/// the stored days of the year by date, with today's live difference last.</summary>
internal sealed record FinanceTodoVm(
    int Year,
    LocalDate Today,
    DateTimeZone Zone,
    Instant? LedgerSyncedAt,
    FinanceLedgerCardsVm? Ledger,
    IReadOnlyList<FinanceTodoAccountVm> Accounts,
    IReadOnlyList<FinanceTodoGroup> Groups,
    IReadOnlyList<string> NotShown,
    IReadOnlyList<ManualTodoItemVm> ManualItems,
    IReadOnlyList<DailyAccountDifferenceVm> Chart)
{
    /// <summary>Unsigned, over the accounts whose source balance is known.</summary>
    public decimal Difference => Accounts.Sum(a => Math.Abs(a.Account.Difference ?? 0m));

    public int OpenCount => Groups.Sum(g => g.Count) + ManualItems.Count;

    /// <summary>Whole days from the row's date to today; null when the row has no date.</summary>
    public int? AgeDays(FinanceTodoRow row) => row.Date is { } date ? DaysTo(date) : null;

    public int AgeDays(ManualTodoItemVm item) => DaysTo(item.CreatedAt.InZone(Zone).Date);

    private int DaysTo(LocalDate date) => Period.Between(date, Today, PeriodUnits.Days).Days;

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

/// <summary>What /Finance/ToDo reads. <paramref name="CreditorsUnavailable"/> and <paramref name="CampsUnavailable"/>
/// say why that source could not be read. <paramref name="Days"/> are the stored days of the year.</summary>
internal sealed record FinanceTodoSources(
    FinanceLedgerCardsVm? Ledger,
    PleoReconcileVm Pleo,
    SupplierReconVm Suppliers,
    IReadOnlyList<Contracts.CreditorAccountRow> Creditors,
    string? CreditorsUnavailable,
    IReadOnlyList<AccountingCampInvoicingDto> Camps,
    string? CampsUnavailable,
    IReadOnlyList<ManualTodoItemVm> ManualItems,
    IReadOnlyList<DailyAccountDifferenceVm> Days);

/// <summary>An open manual item, as the finance admin typed it.</summary>
internal sealed record ManualTodoItemVm(Guid Id, string Text, decimal? Amount, Instant CreatedAt);

/// <summary>The sum over the cash accounts of |source − Holded| on <paramref name="Date"/>, accounts with an unknown
/// source left out.</summary>
internal sealed record DailyAccountDifferenceVm(LocalDate Date, decimal Difference);
