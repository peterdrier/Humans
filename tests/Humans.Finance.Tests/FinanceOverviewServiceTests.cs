using AwesomeAssertions;
using Humans.Budget.Contracts;
using Humans.Finance.Contracts;
using Humans.Finance.Models;
using Humans.Finance.Services;
using Humans.Finance.Domain;
using Humans.Finance.ViewComponents;
using Humans.Pleo.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.Extensions.Logging.Abstractions;
using Humans.Holded.Contracts;
using Humans.Stripe.Contracts;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using Xunit;

namespace Humans.Finance.Tests;

public class FinanceOverviewServiceTests
{
    private FakeCurrentUserContext Caller { get; } = new();
    [HumansFact]
    public void TaxFiling_BeforeDeadline_ShowsLastQuarter()
    {
        var before = FinanceOverviewService.TaxFiling("303", "VAT", new LocalDate(2027, 1, 30), (_, _) => 0m);
        before.Should().Match<FinanceTaxFilingVm>(f =>
            f.Year == 2026 && f.Quarter == 4 && f.IsComplete && f.DueDate == new LocalDate(2027, 1, 30));

        (LocalDate From, LocalDate To) window = default;
        var after = FinanceOverviewService.TaxFiling("111", "IRPF", new LocalDate(2027, 1, 21),
            (from, to) => { window = (from, to); return 0m; });
        after.Should().Match<FinanceTaxFilingVm>(f =>
            f.Year == 2027 && f.Quarter == 1 && !f.IsComplete && f.DueDate == new LocalDate(2027, 4, 20));
        window.Should().Be((new LocalDate(2027, 1, 1), new LocalDate(2027, 1, 21)));
    }

    [HumansFact]
    public void TaxAmounts_CreditNotes_AreNetted()
    {
        var day = new LocalDate(2026, 11, 2).AtStartOfDayInZone(DateTimeZoneProviders.Tzdb["Europe/Madrid"]).ToInstant();
        HoldedLedgerLineInfo Line(int entry, int account, decimal debit, decimal credit) =>
            new(entry, 1, account, day, null, null, debit, credit);
        var (from, to) = (new LocalDate(2026, 10, 1), new LocalDate(2026, 12, 31));

        var vat = FinanceOverviewService.VatDue(
            [Line(1, 47700000, 0m, 100m), Line(2, 47700000, 10m, 0m), Line(4, 47700000, 90m, 0m)],
            [Line(3, 47200000, 30m, 0m), Line(4, 47200000, 0m, 30m)],
            new HashSet<int> { 4 }, from, to, FixedOrgTimeZone.Madrid.Zone);
        vat.Should().Be(60m);

        var irpf = FinanceOverviewService.IrpfDue(
            [Line(5, 47510000, 0m, 50m), Line(6, 47510000, 5m, 0m), Line(7, 47510000, 40m, 0m)],
            new HashSet<int> { 7 }, from, to, FixedOrgTimeZone.Madrid.Zone);
        irpf.Should().Be(45m);
    }

    [HumansFact]
    public void StripeSources_UnlinkedAccounts_SayWhyUnknown()
    {
        var at = Instant.FromUtc(2026, 11, 1, 0, 0);
        var links = new Dictionary<int, string> { [44100003] = "acct_store", [44100004] = "acct_unswept" };

        var sources = FinanceOverviewService.StripeSources([44100003, 44100004, 44100005], links,
            [new StripeAccountBalance("acct_store", 2000m, 500m, at)]);

        sources[44100003].Should().Be(new FinanceAccountSourceVm(2500m, "/Finance/StripeRecon", ReadAt: at, Pending: 500m));
        sources[44100004].Balance.Should().BeNull();
        sources[44100004].Unknown.Should().Contain("acct_unswept");
        sources[44100005].Balance.Should().BeNull();
        sources[44100005].Unknown.Should().NotBeNull();
        sources[44100005].ReconcileUrl.Should().Be("/Settings#finance");
    }

    [HumansFact]
    public void TheGeneric441Account_IsNotAStripeGateway()
    {
        FinanceOverviewService.IsStripeGateway(44100000).Should().BeFalse();
        FinanceOverviewService.IsStripeGateway(44100001).Should().BeTrue();
        FinanceOverviewService.IsStripeGateway(57200001).Should().BeFalse();
    }

    private readonly IHoldedService _holded = Substitute.For<IHoldedService>();
    private readonly Data.IFinanceRepository _repo = Substitute.For<Data.IFinanceRepository>();
    private readonly IStripeMirrorService _stripe = Substitute.For<IStripeMirrorService>();
    private readonly Humans.Audit.Contracts.IAuditLogService _audit = Substitute.For<Humans.Audit.Contracts.IAuditLogService>();

    private FinanceOverviewService LinkService()
    {
        _holded.GetChartAsync(Arg.Any<CancellationToken>()).Returns([
            new HoldedChartAccountInfo(44100001, "Open", null, false, 0m),
            new HoldedChartAccountInfo(44100002, "Archived, holds money", null, true, 0m),
            new HoldedChartAccountInfo(44100003, "Archived, linked", null, true, 0m),
            new HoldedChartAccountInfo(44100004, "Archived, empty", null, true, 0m),
        ]);
        _holded.GetAccountBalancesAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<int, decimal> { [44100002] = 12m });
        _repo.GetStripeLedgerLinksAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<int, string> { [44100003] = "acct_old" });
        _stripe.GetEurBalancesAsync(Arg.Any<CancellationToken>())
            .Returns([new StripeAccountBalance("acct_store", 1m, 0m, Instant.FromUtc(2026, 11, 1, 0, 0))]);
        return new FinanceOverviewService(FixedOrgTimeZone.Madrid, _holded, Substitute.For<IFinanceService>(),
            Substitute.For<IFinanceAdminService>(), Substitute.For<Humans.Expenses.Contracts.IExpenseReportService>(),
            Substitute.For<IBudgetService>(), null!, Substitute.For<IPleoService>(),
            _stripe, Microsoft.Extensions.Options.Options.Create(new SepaOptions()),
            _repo, _audit, TestFinanceCaller.Create(Caller), SystemClock.Instance);
    }

    [HumansFact]
    public async Task StripeLinkSettings_Accounts_ListShownOrLinked()
    {
        var (ledger, _, _) = await LinkService().GetStripeLinkSettingsAsync();

        ledger.Select(a => a.Number).Should().Equal(44100001, 44100002, 44100003);
    }

    [HumansFact]
    public async Task SaveStripeLinks_Choices_StoredWithAudit()
    {
        var service = LinkService();
        var actor = Guid.NewGuid();

        (await service.As(Caller, actor).SaveStripeLinksAsync(new Dictionary<int, string?> { [44100004] = "acct_store" }))
            .Should().NotBeNull();
        (await service.As(Caller, actor).SaveStripeLinksAsync(new Dictionary<int, string?> { [44100001] = "acct_typo" }))
            .Should().NotBeNull();
        await _repo.DidNotReceive().ReplaceStripeLedgerLinksAsync(
            Arg.Any<IReadOnlyDictionary<int, string>>(), Arg.Any<CancellationToken>());

        (await service.As(Caller, actor).SaveStripeLinksAsync(new Dictionary<int, string?>
        { [44100001] = "acct_store", [44100002] = "", [44100003] = "acct_old" })).Should().BeNull();

        await _repo.Received(1).ReplaceStripeLedgerLinksAsync(
            Arg.Is<IReadOnlyDictionary<int, string>>(d =>
                d.Count == 2 && d[44100001] == "acct_store" && d[44100003] == "acct_old"),
            Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(FinanceAuditActions.FinanceStripeLedgerLinksUpdated, Arg.Any<string>(),
            Arg.Any<Guid>(), Arg.Is<string>(d => d.Contains("44100001 → acct_store")), actor,
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansTheory]
    [InlineData(null, false)]
    [InlineData("acct_store", false)]
    [InlineData("acct_typo", false)]
    [InlineData(null, true)]
    [InlineData("acct_store", true)]
    [InlineData("acct_typo", true)]
    public async Task SaveStripeLinks_ZeroAccount_RefusesBeforeReplacingLinks(string? account, bool includeOtherInvalid)
    {
        var service = LinkService();
        var links = new Dictionary<int, string?> { [0] = account, [44100001] = "acct_store" };
        if (includeOtherInvalid) links[44100004] = "acct_store";

        var refusal = await service.As(Caller, Guid.NewGuid()).SaveStripeLinksAsync(links);

        refusal.Should().NotBeNull();
        await _repo.DidNotReceive().ReplaceStripeLedgerLinksAsync(
            Arg.Any<IReadOnlyDictionary<int, string>>(), Arg.Any<CancellationToken>());
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public void CashAccounts_SortsEachGroupWithBanksBeforeStripe()
    {
        var cards = new FinanceLedgerCardsVm(
            [new(57200003, "Bank", 1m), new(57000001, "Cash", 2m)],
            [new(44100002, "Stripe B", 3m), new(44100001, "Stripe A", 4m)], [], 0m, []);

        cards.CashAccounts.Select(a => a.AccountNum).Should().Equal(57000001, 57200003, 44100001, 44100002);
        cards.CashTotal.Should().Be(10m);
    }

    [HumansFact]
    public void StripeReadAt_SeveralLinkedAccounts_IsTheOldestRead()
    {
        var older = Instant.FromUtc(2026, 11, 26, 3, 0);
        var cards = new FinanceLedgerCardsVm([],
            [
                new(44100001, "Stripe A", 1m, new FinanceAccountSourceVm(1m, "/Stripe", ReadAt: older.Plus(Duration.FromDays(1)))),
                new(44100002, "Stripe B", 1m, new FinanceAccountSourceVm(1m, "/Stripe", ReadAt: older)),
                new(44100003, "Unlinked", 1m, new FinanceAccountSourceVm(null, "/Settings#finance", "unlinked")),
            ], [], 0m, []);

        cards.StripeReadAt.Should().Be(older);
    }

    [HumansFact]
    public async Task StripeLinkSettingsComponent_SortsBeforeAssigningFormIndices()
    {
        var overview = LinkService();
        _holded.GetChartAsync(Arg.Any<CancellationToken>()).Returns([
            new HoldedChartAccountInfo(44100003, "Archived, linked", null, true, 0m),
            new HoldedChartAccountInfo(44100002, "Archived, holding money", null, true, 0m),
            new HoldedChartAccountInfo(44100001, "Active", null, false, 0m),
        ]);
        var syncedAt = Instant.FromUtc(2026, 11, 1, 0, 0);
        _stripe.GetEurBalancesAsync(Arg.Any<CancellationToken>()).Returns([
            new StripeAccountBalance("acct_z", 1m, 0m, syncedAt),
            new StripeAccountBalance("acct_A", 1m, 0m, syncedAt),
            new StripeAccountBalance("acct_a", 1m, 0m, syncedAt),
            new StripeAccountBalance("acct_z", 1m, 0m, syncedAt),
        ]);
        _repo.GetSettingsAsync(Arg.Any<CancellationToken>()).Returns(new FinanceSettings());
        var pleo = new PleoBooking(FixedOrgTimeZone.Madrid, Substitute.For<IPleoService>(), _holded,
            Substitute.For<IHoldedWrite>(), _repo, _audit, new PleoBookingState(), TestFinanceCaller.Create(Caller), SystemClock.Instance,
            NullLogger<PleoBooking>.Instance);
        var component = new FinanceSettingsTabViewComponent(overview, pleo)
        {
            ViewComponentContext = new ViewComponentContext
            {
                ViewContext = new ViewContext
                {
                    HttpContext = new DefaultHttpContext()
                }
            }
        };

        var result = await component.InvokeAsync();

        var viewData = result.Should().BeOfType<ViewViewComponentResult>().Which.ViewData;
        viewData.Should().NotBeNull();
        var model = viewData.Model.Should().BeOfType<FinanceSettingsViewModel>().Subject;
        model.Rows.Select(r => r.LedgerAccountNum).Should().Equal(44100001, 44100002, 44100003);
        model.Rows.Select(r => r.Index).Should().Equal(0, 1, 2);
        model.Rows.Last().StripeAccountId.Should().Be("acct_old");
        model.StripeAccounts.Should().Equal("acct_A", "acct_a", "acct_z");
    }

    [HumansFact]
    public void BuildLedgerCards_Taxes_AreFlipped()
    {
        HoldedChartAccountInfo Account(int n, bool archived = false) => new(n, $"A{n}", null, archived, 0m);
        var chart = new[]
        {
            Account(57200001), Account(57200002, archived: true), Account(57200003, archived: true),
            Account(44100001), Account(44000001), Account(47500001),
        };
        var balances = new Dictionary<int, decimal>
        {
            [57200001] = 100m,
            [57200003] = 5m,
            [44100001] = 20m,
            [44000001] = 7m,
            [43000001] = 3m,
            [43000002] = -1m,
            [47500001] = -40m,
        };

        var feed = new FinanceBankFeedVm(3, Instant.FromUtc(2026, 1, 1, 0, 0));
        var cards = FinanceOverviewService.BuildLedgerCards(chart, balances, [],
            new Dictionary<int, FinanceAccountSourceVm> { [57200003] = new(2m, "/Finance/Pleo") }, 57200001, feed);

        cards.Banks.Select(a => a.BankFeed).Should().Equal(feed, null);

        cards.Banks.Select(a => a.AccountNum).Should().Equal(57200001, 57200003);
        cards.Stripe.Select(a => a.AccountNum).Should().Equal(44100001);
        cards.CashTotal.Should().Be(125m);
        cards.Receivables.Select(r => r.Amount).Should().Equal(3m, 7m, 0m);
        cards.TaxesOwed.Should().Be(40m);
        cards.CashAccounts.Where(a => a.Source is not null).Should().ContainSingle()
            .Which.Should().Match<FinanceAccountLineVm>(a => a.AccountNum == 57200003 && a.Difference == -3m);
    }

    [HumansFact]
    public void BuildSepaInProgress_KeepsUnbookedUnwithdrawn()
    {
        static SepaPayoutTransferRow Transfer(decimal amount, long sentAt, Instant? booked = null, Instant? withdrawn = null) =>
            new(Guid.NewGuid(), Guid.NewGuid(), "f.xml", Instant.FromUnixTimeSeconds(sentAt), Guid.NewGuid(),
                Guid.NewGuid(), 41000001, null, "N", "ES**", amount, booked, null, null, null, null, null, null,
                WithdrawnAt: withdrawn);
        var now = Instant.FromUnixTimeSeconds(9);

        var open = FinanceOverviewService.BuildSepaInProgress(
            [Transfer(1m, 2), Transfer(2m, 1), Transfer(3m, 0, booked: now), Transfer(4m, 0, withdrawn: now)]);

        open.Select(t => t.Amount).Should().BeEquivalentTo(new[] { 2m, 1m });
    }

    [HumansFact]
    public void BuildOwed_Creditors_SplitMembersFromSuppliers()
    {
        static CreditorContactBinding Bind() => new(Guid.NewGuid(), "c", null, CreditorContactSource.Auto);
        var rows = new[]
        {
            Row(40000001, 50m, [Bind()]),                              // ready to pay
            Row(40000002, 30m, [Bind()], pending: "f.xml", reason: "in flight"), // in a SEPA file
            Row(40000003, 20m, [Bind(), Bind()], reason: "collision"), // collision: owed, not payable
            Row(40000004, 10m, [Bind()], duplicates: true, reason: "duplicates"), // duplicate docs
            Row(40000005, 70m, [], reason: "unbound"), // supplier
            Row(40000006, -5m, [], reason: "nothing owed"), // prepayment: not owed
        };

        var owed = FinanceOverviewService.BuildOwed(rows, taxesOwed: 9m);
        owed.Should().Be(new FinanceOwedVm(4, 110m, 30m, 1, 70m, 9m));
        owed.Total.Should().Be(189m);
        (owed with { Unavailable = "contacts unreadable" }).Total.Should().BeNull("an unknown creditor total is not zero");

        var recon = new ExpenseReconReport(null, null, null, [], [], [], [], new ExpenseReconTotals(0, 0, 0, 2, 0, 0m, 1, 0));
        var sent = new SepaPayoutTransferRow(
            Guid.NewGuid(), Guid.NewGuid(), "f.xml", Instant.FromUtc(2026, 3, 1, 9, 0), Guid.NewGuid(), Guid.NewGuid(),
            40000002, null, "Ana", "ES**1234", 30m, null, null, null, null, null, null, null);
        var pending = new ExpenseReconLine(Guid.NewGuid(), null, Guid.NewGuid(), "M", "p", 5m, new LocalDate(2026, 1, 1),
            "Queued", ExpenseReconLineStatus.Pending, null, null, null, null, [], 0m);
        var work = FinanceOverviewService.BuildWork([], [.. rows,
            Row(40000007, 60m, [Bind()], reason: "no IBAN")], recon with { Lines = [pending] },
            [sent, sent with { CandidateBankMovementId = "m1" },
                sent with { BatchLine = new SepaBatchLineVm("m2", new LocalDate(2026, 3, 2), -60m, null, false, null) },
                sent with { BookedAt = sent.GeneratedAt },
                sent with { WithdrawnAt = sent.GeneratedAt }]);
        work.ReadyToPay.Should().Be(1);
        work.ReadyToPayAmount.Should().Be(50m);
        work.PushingToHolded.Should().Be(1);
        work.AwaitingBankLine.Should().Be(1);
        work.TransfersToBook.Should().Be(2);
        work.Problems.Should().Be(4);

        // The recon already names 40000004's doubled purchase: the account is not counted again.
        var line = new ExpenseReconLine(Guid.NewGuid(), null, Guid.NewGuid(), "M", "d", 10m, new LocalDate(2026, 1, 1), "",
            ExpenseReconLineStatus.Duplicated, null, 40000004, 1, null, [2], 10m);
        FinanceOverviewService.BuildWork([], rows, recon with { Lines = [line] }, []).Problems.Should().Be(3);

        // An unreadable bank feed leaves the split unknown while a transfer is open, never zero.
        FinanceOverviewService.BuildWork([], rows, recon, [sent], "feed unreadable").TransfersToBook.Should().BeNull();
        FinanceOverviewService.BuildWork([], rows, recon, [], "feed unreadable").TransfersToBook.Should().Be(0);
    }

    [HumansFact]
    public void CreditorMatch_IsTheAccountsSliceOfTheExpenseRecon()
    {
        var user = Guid.NewGuid();
        var transfer = new ExpenseReconOpenTransfer(Guid.NewGuid(), "f.xml", Instant.FromUtc(2026, 1, 1, 0, 0), 5m);
        var member = new ExpenseReconMember(user, "M", 40000001, -20m, -50m, 30m, -10m, MissingLines: 1,
            UnclaimedPurchaseCount: 1, [transfer], [new(new LocalDate(2026, 1, 2), 9, "entry", null, 10m)],
            ExpenseReconMemberStatus.Off, []);
        var duplicated = new ExpenseReconLine(Guid.NewGuid(), null, user, "M", "d", 10m, new LocalDate(2026, 1, 1), "",
            ExpenseReconLineStatus.Duplicated, null, 40000001, 1, null, [2], 10m);
        var orphan = new ExpenseReconOrphan(40000009, 3, new LocalDate(2026, 1, 3), "ER: x", 7m,
            ExpenseReconOrphanKind.UnboundContact);
        var recon = new ExpenseReconReport(null, Instant.FromUtc(2026, 1, 4, 0, 0), null, [], [duplicated], [orphan],
            [member], new ExpenseReconTotals(0, 0, 0, 0, 0, 0m, 0, 0));

        // The member's side: positive is owed to the member.
        CreditorMatchVm.For(recon, 40000001).Should().BeEquivalentTo(
            new CreditorMatchVm(50m, -30m, 10m, -10m, 1, 1, 1, 1));
        CreditorMatchVm.For(recon, 40000001)!.Warnings.Should().HaveCount(4);
        // A second member on the same account: the ledger split is the account's, their Missing line still counts.
        var shared = member with { UserId = Guid.NewGuid(), MissingLines = 2 };
        CreditorMatchVm.For(recon with { Members = [member, shared] }, 40000001).Should().BeEquivalentTo(
            new CreditorMatchVm(50m, -30m, 10m, -10m, 3, 1, 1, 1));
        // No member, but an expense purchase nobody claims.
        CreditorMatchVm.For(recon, 40000009).Should().BeEquivalentTo(new CreditorMatchVm(0m, 0m, 7m, 0m, 0, 1, 0, 0));
        CreditorMatchVm.For(recon, 40000002).Should().BeNull("the recon has nothing on the account");
        CreditorMatchVm.For(recon with { UnavailableReason = "never synced" }, 40000001).Should().BeNull();
    }

    [HumansFact]
    public void BuildBudget_ComparesExpenseCategoriesOnly()
    {
        var yearId = Guid.NewGuid();
        var sound = Category("Sound", -100m);
        var bar = Category("Bar", -200m);
        var tickets = Category("Tickets", 1000m);
        var year = new BudgetYearDetail(yearId, "2026", "2026", BudgetYearStatus.Active, false,
            [new BudgetGroupDetail(Guid.NewGuid(), yearId, "G", 0, false, false, false, null, [sound, bar, tickets])]);

        var budget = FinanceOverviewService.BuildBudget(year,
            [new CategoryActualRow(sound.Id, 130m, []), new CategoryActualRow(tickets.Id, 900m, [])]);

        budget.Planned.Should().Be(300m);
        budget.Spent.Should().Be(130m);
        budget.OverBudget.Should().ContainSingle().Which.Should().Be(new FinanceOverBudgetVm("Sound", 30m));
    }

    [HumansFact]
    public void BuildBudget_EqualOverBudget_UsesGroupSortOrder()
    {
        var yearId = Guid.NewGuid();
        var groups = Enumerable.Range(0, 4).Select(sortOrder =>
        {
            var id = Guid.NewGuid();
            return new BudgetGroupDetail(id, yearId, $"Group {sortOrder}", sortOrder, false, false, false, null,
                [Category($"Category {sortOrder}", -100m)]);
        }).ToList();
        var year = new BudgetYearDetail(yearId, "2026", "2026", BudgetYearStatus.Active, false,
            groups.AsEnumerable().Reverse().ToList());
        var actuals = groups.Select(group => new CategoryActualRow(
            group.Categories[0].Id, group.SortOrder == 3 ? 150m : 125m, [])).ToList();

        var budget = FinanceOverviewService.BuildBudget(year, actuals);

        budget.OverBudget.Select(row => row.Name).Should().Equal(
            groups[3].Categories[0].Name, groups[0].Categories[0].Name, groups[1].Categories[0].Name);
    }

    private static CreditorAccountRow Row(int num, decimal owed, IReadOnlyList<CreditorContactBinding> bindings,
        string? pending = null, bool duplicates = false, string? reason = null) =>
        new(num, $"N{num}", -owed, Math.Max(0m, owed), bindings, PendingPayoutFileName: pending,
            HasDuplicateDocuments: duplicates)
        { NotPayableReason = reason };

    private static BudgetCategoryDetail Category(string name, decimal allocated) =>
        new(Guid.NewGuid(), name, allocated, ExpenditureType.OpEx, null, 0, []);
    private FinanceOverviewService ReconService(SepaOptions sepa, IFinanceAdminService admin, IPleoService pleo, Instant? now = null) =>
        new(FixedOrgTimeZone.Madrid, _holded, Substitute.For<IFinanceService>(), admin,
            Substitute.For<Humans.Expenses.Contracts.IExpenseReportService>(), Substitute.For<IBudgetService>(), null!,
            pleo, _stripe, Microsoft.Extensions.Options.Options.Create(sepa), _repo, _audit, TestFinanceCaller.Create(Caller),
            new FakeClock(now ?? Instant.FromUtc(2026, 12, 10, 12, 0)));

    private FinanceOverviewService Statements(Instant? sync, params HoldedLedgerLineInfo[] lines)
    {
        _holded.GetLedgerSyncedAtAsync().Returns(sync);
        var balances = lines.GroupBy(l => l.AccountNum).ToDictionary(g => g.Key, g => g.Sum(l => l.Debit - l.Credit));
        _holded.GetAccountBalancesAsync().Returns(balances);
        _holded.GetLedgerLinesAsync(Arg.Any<int>()).Returns(c => lines.Where(l => l.AccountNum == c.Arg<int>()).ToList());
        _holded.GetChartAsync().Returns(balances.Select(a =>
            new HoldedChartAccountInfo(a.Key, "Ledger account", null, a.Value == 0m, a.Value)).ToList());
        return ReconService(new SepaOptions(), Substitute.For<IFinanceAdminService>(), Substitute.For<IPleoService>(),
            Instant.FromUtc(2027, 6, 30, 12, 0));
    }

    [HumansFact]
    public async Task GetStatementsAsync_NoSweep_ReportsUnavailable()
    {
        var model = await Statements(null).GetStatementsAsync(null, null, StatementMode.Standard, StatementReport.Balance);
        model.Unavailable.Should().Contain("No ledger sweep");
        model.Current.Should().BeNull();
    }

    [HumansFact]
    public async Task GetStatementsAsync_EmptyLedger_DoesNotInventCash()
    {
        var model = await Statements(Instant.FromUtc(2027, 6, 30, 3, 0))
            .GetStatementsAsync(null, null, StatementMode.Spain, StatementReport.Cash);
        model.Unavailable.Should().Contain("no entries");
        model.Current.Should().BeNull();
    }

    [HumansFact]
    public async Task GetStatementsAsync_AfterSweep_RefusesIncompletePeriod()
    {
        var day = Instant.FromUtc(2027, 6, 28, 3, 0);
        var model = await Statements(day,
                new(1, 1, 57200001, day, "sale", null, 30m, 0m),
                new(1, 2, 70500000, day, "sale", null, 0m, 30m))
            .GetStatementsAsync(null, new LocalDate(2027, 6, 30), StatementMode.Standard, StatementReport.Income);
        model.Unavailable.Should().Contain("predates");
        model.Current.Should().BeNull();
    }

    [HumansFact]
    public async Task GetStatementsAsync_StaleLedger_LabelsLastKnownFigures()
    {
        var day = Instant.FromUtc(2027, 5, 1, 0, 0);
        var model = await Statements(day + Duration.FromDays(2),
                new(1, 1, 57200001, day, "entry", null, 30m, 0m),
                new(1, 2, 70500000, day, "entry", null, 0m, 30m))
            .GetStatementsAsync(null, null, StatementMode.Standard, StatementReport.Cash);
        model.To.Should().Be(new LocalDate(2027, 5, 3));
        model.MirrorIssues.Should().ContainSingle().Which.Message.Should().Contain("last known");
        model.Prior.Should().BeNull();
        model.ComparisonUnavailable.Should().Contain("2027");
        model.Current!.Rows.Single(r => string.Equals(r.Label, "Opening cash", StringComparison.Ordinal)).Amount.Should().BeNull();
        model.Current.Issues.Should().Contain(i => i.Message.Contains("No opening", StringComparison.Ordinal));
    }

    [HumansFact]
    public async Task GetStatementsAsync_YearToDate_OffersOnlyPostedPastYears()
    {
        var older = Instant.FromUtc(2024, 2, 29, 0, 0);
        var prior = Instant.FromUtc(2026, 1, 1, 0, 0);
        var current = Instant.FromUtc(2027, 1, 1, 0, 0);
        var model = await Statements(Instant.FromUtc(2027, 6, 29, 22, 30),
                new(1, 1, 57200001, older, "sale", null, 30m, 0m),
                new(1, 2, 70500000, older, "sale", null, 0m, 30m),
                new(2, 1, 57200001, prior, "sale", null, 50m, 0m),
                new(2, 2, 70500000, prior, "sale", null, 0m, 50m),
                new(3, 1, 57200001, current, "sale", null, 70m, 0m),
                new(3, 2, 70500000, current, "sale", null, 0m, 70m))
            .GetStatementsAsync(null, null, StatementMode.Standard, StatementReport.Income);

        model.PastYears.Should().Equal(2026, 2024);
        model.From.Should().Be(new LocalDate(2027, 1, 1));
        model.To.Should().Be(new LocalDate(2027, 6, 30));
        model.Current!.Rows[0].Amount.Should().Be(70m);
        model.Prior!.Rows[0].Amount.Should().Be(50m);
    }

    [HumansFact]
    public async Task GetStatementsAsync_OldSweep_DoesNotMislabelLastYear()
    {
        var prior = Instant.FromUtc(2025, 4, 1, 0, 0);
        var latest = Instant.FromUtc(2026, 12, 30, 0, 0);
        var service = Statements(latest,
            new(1, 1, 57200001, prior, "sale", null, 50m, 0m),
            new(1, 2, 70500000, prior, "sale", null, 0m, 50m),
            new(2, 1, 57200001, latest, "sale", null, 70m, 0m),
            new(2, 2, 70500000, latest, "sale", null, 0m, 70m));

        var model = await service.GetStatementsAsync(null, null, StatementMode.Standard, StatementReport.Income);
        model.Current.Should().BeNull();
        model.Unavailable.Should().Contain("No ledger sweep has finished in 2027");
        model.PastYears.Should().Equal(2025);
        var custom = await service.GetStatementsAsync(null, new LocalDate(2026, 12, 30), StatementMode.Standard, StatementReport.Income);
        custom.Current!.Rows[0].Amount.Should().Be(70m);
    }

    [HumansFact]
    public async Task GetStatementsAsync_ArchivedZeroNetAccount_PreservesPriorComparison()
    {
        var first = Instant.FromUtc(2026, 6, 1, 0, 0);
        var next = Instant.FromUtc(2027, 6, 1, 0, 0);
        var model = await Statements(Instant.FromUtc(2027, 6, 30, 3, 0),
                new(1, 1, 57200001, first, "entry", null, 75m, 0m),
                new(1, 2, 70500000, first, "entry", null, 0m, 75m),
                new(2, 1, 57200001, next, "reversal", null, 0m, 75m),
                new(2, 2, 70500000, next, "reversal", null, 75m, 0m))
            .GetStatementsAsync(new LocalDate(2027, 6, 1), null, StatementMode.Standard, StatementReport.Income);
        model.Current!.Rows[0].Amount.Should().Be(-75m);
        model.Prior!.From.Should().Be(new LocalDate(2026, 6, 1));
        model.Prior.To.Should().Be(new LocalDate(2026, 6, 30));
        model.Prior.Rows[0].Amount.Should().Be(75m);
        model.MirrorIssues.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetStatementsAsync_QuietJanuaryFirst_CarriesPreviousBookWithWarning()
    {
        var opening = Instant.FromUtc(2026, 1, 1, 0, 0);
        var next = Instant.FromUtc(2027, 1, 2, 0, 0);
        var service = Statements(Instant.FromUtc(2027, 6, 30, 3, 0),
            new(1, 1, 57200001, opening, "opening", null, 50m, 0m),
            new(1, 2, 10100000, opening, "opening", null, 0m, 50m),
            new(2, 1, 57200001, next, "sale", null, 25m, 0m),
            new(2, 2, 70500000, next, "sale", null, 0m, 25m));

        var model = await service.GetStatementsAsync(null, new LocalDate(2027, 1, 1), StatementMode.Standard, StatementReport.Cash);

        model.Unavailable.Should().BeNull();
        model.Current!.Rows.Single(r => string.Equals(r.Label, "Closing cash", StringComparison.Ordinal)).Amount.Should().Be(50m);
        model.Current.Issues.Should().Contain(i => i.Message.Contains("carry forward", StringComparison.Ordinal));
        model.Prior.Should().NotBeNull();
    }

    [HumansFact]
    public async Task GetStatementsAsync_MissingYear_DoesNotCarryComparisonAcrossGap()
    {
        var first = Instant.FromUtc(2025, 1, 1, 0, 0);
        var next = Instant.FromUtc(2027, 1, 1, 0, 0);
        var service = Statements(Instant.FromUtc(2027, 6, 30, 3, 0),
            new(1, 1, 57200001, first, "opening", null, 50m, 0m),
            new(1, 2, 10100000, first, "opening", null, 0m, 50m),
            new(2, 1, 57200001, next, "opening", null, 50m, 0m),
            new(2, 2, 10100000, next, "opening", null, 0m, 50m));
        var model = await service.GetStatementsAsync(new LocalDate(2027, 6, 1), null, StatementMode.Standard, StatementReport.Income);
        model.Current!.Rows[0].Amount.Should().Be(0m);
        model.Prior.Should().BeNull();
        model.ComparisonUnavailable.Should().Contain("2026");

        var absent = await service.GetStatementsAsync(null, new LocalDate(2026, 12, 31), StatementMode.Standard, StatementReport.Balance);
        absent.Unavailable.Should().Contain("2026");
        absent.Current.Should().BeNull();
        absent.PastYears.Should().Equal(2025);
        var invalid = await service.GetStatementsAsync(new LocalDate(2027, 6, 2), new LocalDate(2027, 6, 1),
            StatementMode.Standard, StatementReport.Income);
        invalid.Unavailable.Should().Contain("start date");
        invalid.PastYears.Should().Equal(2025);
    }

    [HumansFact]
    public async Task GetStatementsAsync_ChartGaps_ExposesDifferences()
    {
        var day = Instant.FromUtc(2027, 5, 1, 0, 0);
        var service = Statements(day,
            new(1, 1, 57200001, day, "entry", null, 30m, 0m),
            new(1, 2, 42000000, day, "entry", null, 0m, 30m));
        _holded.GetChartAsync().Returns([new HoldedChartAccountInfo(57200001, "Bank", null, false, 25m)]);

        var model = await service.GetStatementsAsync(null, null, StatementMode.Standard, StatementReport.Balance);
        model.MirrorIssues.Should().Contain(i => i.Account == 42000000 && i.Message.Contains("Missing", StringComparison.Ordinal));
        model.MirrorIssues.Should().Contain(i => i.Account == 57200001 && i.Difference == 5m);
        model.Current!.Issues.Should().Contain(i => i.Account == 42000000 && i.Difference == 30m);
        model.Current.Rows[^1].Amount.Should().Be(30m);
    }

    [HumansFact]
    public async Task GetStatementsAsync_YearShortcut_OverridesPreviousDates()
    {
        var end = Instant.FromUtc(2024, 12, 31, 22, 59);
        var next = end + Duration.FromMinutes(1);
        var service = Statements(Instant.FromUtc(2027, 6, 30, 3, 0),
            new(1, 1, 57200001, end, "sale", null, 50m, 0m),
            new(1, 2, 70500000, end, "sale", null, 0m, 50m),
            new(2, 1, 57200001, next, "sale", null, 70m, 0m),
            new(2, 2, 70500000, next, "sale", null, 0m, 70m));
        var model = await service.GetStatementsAsync(new LocalDate(2025, 1, 1), new LocalDate(2025, 2, 1),
            StatementMode.Spain, StatementReport.Income, year: 2024);
        model.Period.Should().Be("2024");
        model.From.Should().Be(new LocalDate(2024, 1, 1));
        model.To.Should().Be(new LocalDate(2024, 12, 31));
        model.Annual.Should().BeTrue();
        model.Current!.Rows.Single(r => string.Equals(r.Label, "A.5 · Excedente del ejercicio", StringComparison.Ordinal))
            .Amount.Should().Be(50m);
    }

    private FinanceOverviewService TaxService() =>
        ReconService(new SepaOptions(), Substitute.For<IFinanceAdminService>(), Substitute.For<IPleoService>());

    [HumansFact]
    public async Task TaxForms_Unswept_ShowsNoAmounts()
    {
        var service = TaxService();
        _holded.GetLedgerSyncedAtAsync().Returns((Instant?)null);
        var report = await service.GetTaxFormsAsync(null, null);

        report.Quarter.Should().Be(3);
        report.Unavailable.Should().Contain("No ledger sweep");
        report.Boxes.Should().OnlyContain(b => b.Amount == null);
        await _holded.DidNotReceive().GetAccountBalancesAsync();
    }

    [HumansFact]
    public async Task TaxForms_IncompleteSweep_DeniesClosedQuarter()
    {
        _holded.GetLedgerSyncedAtAsync().Returns(Instant.FromUtc(2026, 9, 30, 8, 0));
        var report = await TaxService().GetTaxFormsAsync(2026, 3);

        report.Unavailable.Should().Contain("does not cover");
        report.Boxes.Should().OnlyContain(b => b.Amount == null);
    }

    [HumansFact]
    public async Task TaxForms_StaleMirror_CutsOffInMadrid()
    {
        _holded.GetLedgerSyncedAtAsync().Returns(Instant.FromUtc(2026, 10, 4, 12, 0));
        var before = Instant.FromUtc(2026, 9, 30, 21, 59);
        var after = before + Duration.FromMinutes(1);
        _holded.GetAccountBalancesAsync().Returns(new Dictionary<int, decimal> { [47700000] = -36m, [43000000] = 36m });
        _holded.GetChartAsync().Returns([new HoldedChartAccountInfo(47200000, "VAT", null, false, 0m)]);
        _holded.GetLedgerLinesAsync(47700000).Returns([
            new(1, 1, 47700000, before, null, null, 0m, 21m), new(2, 1, 47700000, after, null, null, 0m, 15m)]);
        _holded.GetLedgerLinesAsync(43000000).Returns([
            new(1, 2, 43000000, before, null, null, 21m, 0m), new(2, 2, 43000000, after, null, null, 15m, 0m)]);

        var report = await TaxService().GetTaxFormsAsync(2026, 3);

        report.Unavailable.Should().BeNull();
        report.Boxes.Select(b => b.Amount).Should().Equal(21m, 0m, 21m, null);
        report.Warnings.Should().Contain(w => w.Contains("overdue", StringComparison.Ordinal));
        report.Warnings.Should().Contain(w => w.Contains("47700000", StringComparison.Ordinal));
    }

    [HumansFact]
    public async Task TaxForms_MissingLedgerLines_WithholdsTotals()
    {
        _holded.GetLedgerSyncedAtAsync().Returns(Instant.FromUtc(2026, 12, 10, 12, 0));
        _holded.GetAccountBalancesAsync().Returns(new Dictionary<int, decimal> { [47200000] = 20m });
        _holded.GetChartAsync().Returns([]);
        _holded.GetLedgerLinesAsync(47200000).Returns([]);

        var report = await TaxService().GetTaxFormsAsync(2026, 4);

        report.Unavailable.Should().Contain("47200000");
        report.Boxes.Should().OnlyContain(b => b.Amount == null);
    }

    private static HoldedPurchaseDocInfo SupplierDoc(string id, string? contactId, decimal total, decimal? pending) =>
        new(id, id, "Vendor", contactId, null, new LocalDate(2026, 5, 1), total, true, null, [], null, "https://h/" + id,
            pending);

    [HumansFact]
    public async Task SupplierRecon_NoTreasuryAccount_SaysWhy()
    {
        _holded.GetPurchaseDocumentsAsync(Arg.Any<CancellationToken>()).Returns(new HoldedPurchaseDocMirror(
            Instant.FromUtc(2026, 12, 1, 3, 0), "Idle", null, 3, null,
            [SupplierDoc("a", "v", 10m, 0m), SupplierDoc("b", "v", 10m, 10m), SupplierDoc("m", "member", 10m, 10m)]));
        _holded.GetContactsAsync(Arg.Any<CancellationToken>()).Returns(TestContacts.Synced([]));
        _repo.GetCreditorContactsAsync(Arg.Any<CancellationToken>())
            .Returns([new HoldedCreditorContact { HoldedContactId = "member" }]);

        var vm = await ReconService(new SepaOptions(), Substitute.For<IFinanceAdminService>(), Substitute.For<IPleoService>())
            .GetSupplierReconAsync(null);

        vm.Year.Should().Be(2026);
        vm.FeedUnavailable.Should().Contain("Sepa:TreasuryAccountId");
        vm.BankLines.Should().BeEmpty();
        vm.Duplicates.Should().ContainSingle().Which.Docs.Select(d => d.Id).Should().BeEquivalentTo(["a", "b"]);
        await _holded.DidNotReceiveWithAnyArgs().SyncBankMovementsAsync(default!, default, default);
    }

    [HumansFact]
    public async Task SupplierRecon_SepaPairedLine_NotSupplierWork()
    {
        _holded.GetPurchaseDocumentsAsync(Arg.Any<CancellationToken>()).Returns(new HoldedPurchaseDocMirror(
            Instant.FromUtc(2026, 12, 1, 3, 0), "Idle", null, 1, null, [SupplierDoc("open", "v", 80m, 80m)]));
        _holded.GetContactsAsync(Arg.Any<CancellationToken>()).Returns(TestContacts.Synced([]));
        _repo.GetCreditorContactsAsync(Arg.Any<CancellationToken>()).Returns([]);
        _holded.GetBankMovementsAsync("sabadell", new LocalDate(2026, 1, 1), new LocalDate(2026, 12, 10),
                Arg.Any<CancellationToken>())
            .Returns(new HoldedBankMovementMirror(Instant.FromUtc(2026, 12, 10, 0, 0),
            [
                new HoldedBankMovementDto { Id = "m1", Date = new LocalDate(2026, 5, 2), Amount = -30m, Status = "pending" },
                new HoldedBankMovementDto { Id = "m2", Date = new LocalDate(2026, 5, 3), Amount = -80m, Status = "pending" },
            ]));
        var admin = Substitute.For<IFinanceAdminService>();
        var booked = new SepaPayoutTransferRow(
            Guid.NewGuid(), Guid.NewGuid(), "f.xml", Instant.FromUtc(2026, 5, 1, 9, 0), Guid.NewGuid(), Guid.NewGuid(),
            40000002, null, "Ana", "ES**1234", 30m, Instant.FromUtc(2026, 5, 2, 9, 0), null, "m1", null, null, null, null);
        admin.GetSepaPayoutsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(([booked], null, [], null, null));
        var pleo = Substitute.For<IPleoService>();
        pleo.GetSettledEntriesAsync(Arg.Any<LocalDate>(), Arg.Any<LocalDate>(), Arg.Any<CancellationToken>()).Returns([]);

        var vm = await ReconService(new SepaOptions { TreasuryAccountId = "sabadell" }, admin, pleo)
            .GetSupplierReconAsync(2026);

        vm.BankLines.ToDictionary(l => l.MovementId, l => l.Kind, StringComparer.Ordinal).Should().BeEquivalentTo(
            new Dictionary<string, SupplierBankLineKind>(StringComparer.Ordinal)
            {
                ["m1"] = SupplierBankLineKind.SepaPayout,
                ["m2"] = SupplierBankLineKind.Outgoing,
            });
        vm.BankLines.Single(l => string.Equals(l.MovementId, "m2", StringComparison.Ordinal)).Candidates.Should().ContainSingle(d => string.Equals(d.Id, "open", StringComparison.Ordinal));
        vm.FeedFrom.Should().Be(new LocalDate(2026, 5, 2));
    }

    [HumansFact]
    public async Task StripeRecon_Accounts_ShownOrLinked()
    {
        var service = LinkService();
        _holded.GetLedgerLinesAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([]);
        _stripe.GetAccountActivityAsync(Arg.Any<CancellationToken>()).Returns([]);

        var vm = await service.GetStripeReconAsync(2026);

        vm.Accounts.Select(a => a.AccountNum).Should().Equal(44100001, 44100002, 44100003);
        vm.Accounts.Single(a => a.AccountNum == 44100003).StripeAccountId.Should().Be("acct_old");
        vm.FeedUnavailable.Should().NotBeNull();
    }
}
