using System.Globalization;
using AwesomeAssertions;
using Humans.Finance.Contracts;
using Humans.Finance.Models;
using Humans.Finance.Services;
using Humans.Pleo.Contracts;
using Humans.Store.Contracts;
using NodaTime;
using Xunit;

namespace Humans.Finance.Tests;

public class FinanceTodoTests
{
    private static readonly LocalDate Today = new(2026, 12, 20);
    private static readonly PleoWalletBalance Wallet = new(0m, Instant.FromUtc(2026, 12, 20, 3, 0));

    private static AccountingCampInvoicingDto Camp(string name, decimal total, decimal balance, string? refusal = null,
        bool open = true) => new(2026, Guid.NewGuid(), name, open ? OrderState.Open : OrderState.InvoiceIssued, total,
        balance, refusal, Instant.FromUtc(2026, 6, 1, 0, 0));

    private static PleoSpendRow Spend(string id, decimal amount, PleoSpendState state) =>
        new(new PleoEntryInfo(id, "spend", null, Instant.FromUtc(2026, 6, 1, 0, 0), amount, "Shop " + id, null, null, false),
            new LocalDate(2026, 6, 1), state, null, null);

    private static SupplierDocVm Doc(string id, decimal total, decimal? pending) =>
        new(id, "F-" + id, "Supplier " + id, "c" + id, new LocalDate(2026, 3, 1), total, pending, true, false, null,
            "https://app.holded.com/" + id);

    private static CreditorAccountRow Creditor(int num, decimal balance, bool bound) =>
        new(num, "Legal Name " + num.ToString(CultureInfo.InvariantCulture), balance, Math.Max(0m, -balance),
            bound ? [new CreditorContactBinding(Guid.NewGuid(), "c", num, CreditorContactSource.Manual)] : []);

    private static FinanceTodoSources Sources(
        PleoWalletBalance? wallet = null, IReadOnlyList<AccountingCampInvoicingDto>? camps = null, string? campsUnavailable = null,
        IReadOnlyList<ManualTodoItemVm>? manual = null) =>
        new(new FinanceLedgerCardsVm([], [], [], 0m, []),
            new PleoReconcileVm(wallet, 0m, Instant.FromUtc(2026, 12, 20, 3, 0), null,
                new PleoLedgerView([], [], [], [], [], [], [], new HashSet<string>(StringComparer.Ordinal)), [], null),
            new SupplierReconVm(2026, Instant.FromUtc(2026, 12, 20, 3, 0), Instant.FromUtc(2026, 12, 20, 3, 0), null, null,
                [], [], [], []),
            [], null, camps ?? [], campsUnavailable, manual ?? [], []);

    [HumansFact]
    public void CampRows_Balance_PicksKind()
    {
        var rows = FinanceTodo.CampRows([
            Camp("Ready", 100m, 0m),
            Camp("Refused", 90m, 0m, "No tax id"),
            Camp("Owes", 80m, 30m),
            Camp("Refund", 70m, -20m),
            Camp("Closed", 60m, 0m, open: false),
        ], DateTimeZone.Utc).ToList();

        rows.Select(r => (r.Item, r.Kind, r.Amount, r.Note)).Should().Equal(
            ("Ready", FinanceTodoKind.CampsReadyToInvoice, 100m, null),
            ("Refused", FinanceTodoKind.CampsNotReady, 90m, "No tax id"),
            ("Owes", FinanceTodoKind.CampsOweUs, 30m, null),
            ("Refund", FinanceTodoKind.CampRefunds, 20m, null));
    }

    [HumansFact]
    public void PleoRows_Unbooked_ShowsSpendPositive()
    {
        var rows = FinanceTodo.PleoRows([
            Spend("a", -50m, PleoSpendState.Ready),
            Spend("b", 10m, PleoSpendState.NotMapped),
            Spend("c", -99m, PleoSpendState.Booked),
        ]).ToList();

        rows.Select(r => (r.Item, r.Amount, r.Note)).Should().Equal(
            ("Shop a", 50m, "Ready to book"), ("Shop b", -10m, "Category not mapped"));
    }

    [HumansFact]
    public void BillRows_UnlinkedBankLine_NamesTheLine()
    {
        var unpaid = Doc("1", 100m, 100m);
        var line = new SupplierBankLine("m1", new LocalDate(2026, 11, 27), -100m, "Transfer", "pending",
            SupplierBankLineKind.Outgoing, [unpaid]);

        var rows = FinanceTodo.BillRows([unpaid, Doc("2", 50m, 20m), Doc("3", 40m, 0m)], [line]).ToList();

        rows.Select(r => r.Amount).Should().Equal(100m, 20m);
        rows[0].Note.Should().StartWith("Matches bank line").And.EndWith("not linked");
        rows[1].Note.Should().BeNull();
    }

    [HumansFact]
    public void BankLineRows_Kind_PicksFixPage()
    {
        var rows = FinanceTodo.BankLineRows([
            new SupplierBankLine("s", Today, -40m, "SEPA", "p", SupplierBankLineKind.SepaPayout, []),
            new SupplierBankLine("t", Today, -30m, "Pleo", "p", SupplierBankLineKind.PleoTopUp, []),
            new SupplierBankLine("o", Today, -20m, "Shop", "p", SupplierBankLineKind.Outgoing, []),
            new SupplierBankLine("i", Today, 10m, null, "p", SupplierBankLineKind.Incoming, []),
        ], "/recon").ToList();

        rows.Select(r => (r.FixIn, r.Amount, r.Note)).Should().Equal(
            ("SEPA payouts", -40m, null), ("Pleo reconcile", -30m, null),
            ("Supplier recon", -20m, "No record in Humans"), ("Supplier recon", 10m, "No record in Humans"));
    }

    [HumansFact]
    public void CreditorRows_Sign_SplitsOwedFromOwing()
    {
        var rows = FinanceTodo.CreditorRows([
            Creditor(40000001, 25m, bound: false),
            Creditor(40000002, -25m, bound: false),
            Creditor(40000003, -15m, bound: true),
            Creditor(40000004, 5m, bound: true),
        ]).ToList();

        rows.Select(r => (r.Kind, r.Amount, r.Member is not null)).Should().Equal(
            (FinanceTodoKind.SuppliersInDebit, 25m, false),
            (FinanceTodoKind.MembersWeOwe, 15m, true),
            (FinanceTodoKind.MembersOweUs, 5m, true));
        rows.Where(r => r.Member is not null).Should().OnlyContain(r => !r.Item.Contains("Legal Name"));
    }

    [HumansFact]
    public void Groups_ManyRows_ShowsTopTenPlusRest()
    {
        var rows = Enumerable.Range(1, 12)
            .Select(i => new FinanceTodoRow(FinanceTodoKind.BankLines, "l" + i.ToString(CultureInfo.InvariantCulture), null, null, null, i % 2 == 0 ? -i : i, "x"))
            .Append(new FinanceTodoRow(FinanceTodoKind.UnpaidBills, "b", null, null, null, 1000m, "x"))
            .ToList();

        var groups = FinanceTodo.Groups(rows,
            [FinanceTodoKind.MembersOweUs, FinanceTodoKind.BankLines, FinanceTodoKind.UnpaidBills], 2026);

        groups.Select(g => g.Kind).Should().Equal(
            FinanceTodoKind.UnpaidBills, FinanceTodoKind.BankLines, FinanceTodoKind.MembersOweUs);
        var bank = groups[1];
        bank.Rows.Should().HaveCount(10).And.OnlyContain(r => Math.Abs(r.Amount) >= 3m);
        (bank.More, bank.MoreAmount).Should().Be((2, 1m - 2m));
        groups[2].Count.Should().Be(0);
    }

    [HumansFact]
    public void Build_UnreadSource_IsNotDone()
    {
        var vm = FinanceTodo.Build(2026, Today, DateTimeZone.Utc, Sources(wallet: null, campsUnavailable: "not read"));

        vm.Groups.Select(g => g.Kind).Should().NotContain([FinanceTodoKind.PleoEntries, FinanceTodoKind.CampsOweUs]);
        vm.NotShown.Should().HaveCount(2);
        vm.AllDone.Should().BeFalse();
    }

    [HumansFact]
    public void Build_EverySourceEmpty_IsAllDone()
    {
        var vm = FinanceTodo.Build(2026, Today, DateTimeZone.Utc, Sources(wallet: Wallet));

        vm.Groups.Should().HaveCount(10).And.OnlyContain(g => g.Count == 0);
        vm.Lines.Should().HaveCount(10).And.OnlyContain(l => l.Row == null);
        vm.AllDone.Should().BeTrue();
    }

    [HumansFact]
    public void Build_OpenManualItem_IsNotAllDone()
    {
        var vm = FinanceTodo.Build(2026, Today, DateTimeZone.Utc, Sources(wallet: Wallet,
            manual: [new ManualTodoItemVm(Guid.NewGuid(), "Ice bill", 20m, Instant.FromUtc(2026, 12, 8, 9, 0))]));

        vm.OpenCount.Should().Be(1);
        vm.AllDone.Should().BeFalse();
        vm.AgeDays(vm.ManualItems[0]).Should().Be(12);
    }

    [HumansTheory]
    [InlineData(2026, 3)]
    [InlineData(2025, 2)]
    public void Chart_CurrentYear_EndsOnLiveValue(int year, int points)
    {
        var stored = new[]
        {
            new DailyAccountDifferenceVm(Today, 50m),
            new DailyAccountDifferenceVm(Today.PlusDays(-9), 90m),
            new DailyAccountDifferenceVm(Today.PlusDays(-1), 70m),
        }.Where(d => year == Today.Year || d.Date != Today);

        var chart = FinanceTodo.Chart(stored, year, Today, live: 40m);

        chart.Should().HaveCount(points).And.BeInAscendingOrder(d => d.Date);
        if (year == Today.Year) chart[^1].Should().Be(new DailyAccountDifferenceVm(Today, 40m));
    }

    [HumansFact]
    public void Difference_NoKnownSource_IsNull()
    {
        FinanceTodo.Difference(null).Should().BeNull();
        FinanceTodo.Difference(new FinanceLedgerCardsVm([new FinanceAccountLineVm(57200001, "Bank", 10m)], [], [], 0m, []))
            .Should().BeNull();
        FinanceTodo.Difference(new FinanceLedgerCardsVm([
            new FinanceAccountLineVm(57200003, "Pleo", 100m, new FinanceAccountSourceVm(90m, "/Finance/Pleo")),
            new FinanceAccountLineVm(57200001, "Bank", 10m),
        ], [new FinanceAccountLineVm(44100001, "Stripe", 5m, new FinanceAccountSourceVm(8m, "/Finance/StripeRecon"))], [], 0m, []))
            .Should().Be(13m);
    }
}
