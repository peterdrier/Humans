using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Base.Authorization;
using Humans.Budget.Contracts;
using Humans.Expenses.Contracts;
using Humans.Finance.Contracts;
using Humans.Finance.Data;
using Humans.Finance.Domain;
using Humans.Finance.Jobs;
using Humans.Finance.Models;
using Humans.Finance.Services;
using Humans.Holded.Contracts;
using Humans.Pleo.Contracts;
using Humans.Store.Contracts;
using Humans.Stripe.Contracts;
using Humans.Tickets.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace Humans.Finance.Tests;

public class FinanceTodoServiceTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 12, 20, 2, 50);

    private readonly FakeCurrentUserContext _caller = new();
    private readonly IHoldedService _holded = TestContacts.Holded();
    private readonly IPleoService _pleo = Substitute.For<IPleoService>();
    private readonly IFinanceService _finance = Substitute.For<IFinanceService>();
    private readonly IStoreAccountingRead _store = Substitute.For<IStoreAccountingRead>();
    private readonly IFinanceRepository _repo = Substitute.For<IFinanceRepository>();
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();

    public FinanceTodoServiceTests()
    {
        _holded.GetLedgerSyncedAtAsync(Arg.Any<CancellationToken>()).Returns((Instant?)null);
        _finance.ListCreditorAccountsAsync(Arg.Any<CancellationToken>()).Returns(([], [], "not read"));
        _repo.GetOpenManualTodoItemsAsync(Arg.Any<CancellationToken>()).Returns([]);
        _repo.GetDailyAccountDifferencesAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([]);
        _repo.GetSettingsAsync(Arg.Any<CancellationToken>()).Returns(new FinanceSettings());
        _repo.GetPleoBookingClaimsAsync(Arg.Any<CancellationToken>()).Returns(new HashSet<string>(StringComparer.Ordinal));
        _repo.GetPleoReceiptUploadsAsync(Arg.Any<CancellationToken>()).Returns([]);
        _holded.GetPurchaseDocumentsAsync(Arg.Any<CancellationToken>())
            .Returns(new HoldedPurchaseDocMirror(null, "Idle", null, 0, null, []));
    }

    private FinanceTodoService Make()
    {
        var clock = new FakeClock(Now);
        var budget = Substitute.For<IBudgetService>();
        var overview = new FinanceOverviewService(FixedOrgTimeZone.Madrid, _holded, _finance,
            Substitute.For<IFinanceAdminService>(), Substitute.For<IExpenseReportService>(), budget,
            new CashFlowService(budget, Substitute.For<ITicketService>()), _pleo, Substitute.For<IStripeMirrorService>(),
            Microsoft.Extensions.Options.Options.Create(new SepaOptions()), _repo, _audit,
            TestFinanceCaller.Create(_caller), clock);
        var pleo = new PleoBooking(FixedOrgTimeZone.Madrid, _pleo, _holded, Substitute.For<IHoldedWrite>(), _repo, _audit,
            new PleoBookingState(), TestFinanceCaller.Create(_caller), clock, NullLogger<PleoBooking>.Instance);
        return new FinanceTodoService(FixedOrgTimeZone.Madrid, clock, overview, pleo, _finance, _store,
            _repo, _audit, TestFinanceCaller.Create(_caller));
    }

    /// <summary>One cash account, Pleo, whose source is known: Holded 100, the wallet 90.</summary>
    private void PleoAccountOff()
    {
        _holded.GetLedgerSyncedAtAsync(Arg.Any<CancellationToken>()).Returns(Now);
        _holded.GetChartAsync(Arg.Any<CancellationToken>())
            .Returns([new HoldedChartAccountInfo(PleoBooking.PleoTreasury, "Pleo", null, false, 100m)]);
        _holded.GetAccountBalancesAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<int, decimal> { [PleoBooking.PleoTreasury] = 100m });
        _pleo.GetWalletBalanceAsync(Arg.Any<CancellationToken>()).Returns(new PleoWalletBalance(90m, Now));
    }

    [HumansFact]
    public async Task GetAsync_StoreRefusesViewer_ListsCampsNotShown()
    {
        _store.GetCampInvoicingAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new AccessDeniedException("Only a Store Admin does this."));

        var vm = await Make().GetAsync(2026);

        vm.NotShown.Should().Contain(r => r.StartsWith("Store camps: ", StringComparison.Ordinal));
        vm.Groups.Should().NotContain(g => g.Kind == FinanceTodoKind.CampsReadyToInvoice);
    }

    [HumansFact]
    public async Task GetAsync_StoreReads_ListsCampKinds()
    {
        _store.GetCampInvoicingAsync(2026, Arg.Any<CancellationToken>()).Returns([
            new AccountingCampInvoicingDto(2026, Guid.NewGuid(), "Olive Odyssey", OrderState.Open, 120m, 0m, null, Now),
        ]);

        var vm = await Make().GetAsync(2026);

        vm.NotShown.Should().NotContain(r => r.StartsWith("Store camps", StringComparison.Ordinal));
        vm.Groups.Single(g => g.Kind == FinanceTodoKind.CampsReadyToInvoice).Rows.Should().ContainSingle()
            .Which.Item.Should().Be("Olive Odyssey");
    }

    [HumansTheory]
    [InlineData("   ", "Write what is still open.")]
    [InlineData(null, "Keep the item to 200 characters; it has 201.")]
    public async Task AddManualItem_BadText_RefusedUnwritten(string? text, string refusal)
    {
        (await Make().As(_caller, Guid.NewGuid()).AddManualItemAsync(text ?? new string('x', 201), null))
            .Should().Be(refusal);

        await _repo.DidNotReceive().AddManualTodoItemAsync(Arg.Any<ManualTodoItem>(), Arg.Any<CancellationToken>());
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task AddManualItem_Text_StoredWithAudit()
    {
        var actor = Guid.NewGuid();

        (await Make().As(_caller, actor).AddManualItemAsync("  Ice bill, not booked ", 20m)).Should().BeNull();

        await _repo.Received(1).AddManualTodoItemAsync(
            Arg.Is<ManualTodoItem>(i => i.Text == "Ice bill, not booked" && i.Amount == 20m && i.CreatedAt == Now),
            Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(FinanceAuditActions.FinanceManualTodoItemAdded, Arg.Any<string>(),
            Arg.Any<Guid>(), Arg.Is<string>(d => d.Contains("Ice bill, not booked")), actor,
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task AddManualItem_NotFinanceAdmin_Denied()
    {
        var roles = Substitute.For<Humans.Auth.Contracts.ISystemRoleService>();
        var service = new FinanceTodoService(FixedOrgTimeZone.Madrid, new FakeClock(Now), null!, TestPleo.Booking(),
            _finance, _store, _repo, _audit, TestFinanceCaller.Create(_caller, roles));

        var add = () => service.As(_caller, Guid.NewGuid()).AddManualItemAsync("Ice bill", null);

        await add.Should().ThrowAsync<AccessDeniedException>();
        await _repo.DidNotReceive().AddManualTodoItemAsync(Arg.Any<ManualTodoItem>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task MarkManualItemDone_OpenItem_AuditedOnce()
    {
        var item = new ManualTodoItem { Id = Guid.NewGuid(), Text = "Ice bill", CreatedAt = Now };
        _repo.GetOpenManualTodoItemsAsync(Arg.Any<CancellationToken>()).Returns([item]);
        _repo.MarkManualTodoItemDoneAsync(item.Id, Now, Arg.Any<CancellationToken>()).Returns(true);
        var actor = Guid.NewGuid();
        var service = Make().As(_caller, actor);

        (await service.MarkManualItemDoneAsync(item.Id)).Should().BeTrue();
        (await service.MarkManualItemDoneAsync(Guid.NewGuid())).Should().BeFalse();

        await _audit.Received(1).LogAsync(FinanceAuditActions.FinanceManualTodoItemDone, Arg.Any<string>(),
            item.Id, Arg.Is<string>(d => d.Contains("Ice bill")), actor, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task RecordDailyDifference_NoKnownSource_WritesNothing()
    {
        (await Make().RecordDailyDifferenceAsync()).Should().BeNull();

        await _repo.DidNotReceive().UpsertDailyAccountDifferenceAsync(
            Arg.Any<DailyAccountDifference>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task RecordDailyDifference_KnownSource_StoresOrgZoneDay()
    {
        PleoAccountOff();

        (await Make().RecordDailyDifferenceAsync()).Should().Be(10m);

        // 02:50 UTC is 03:50 in Madrid, the same calendar day.
        await _repo.Received(1).UpsertDailyAccountDifferenceAsync(
            Arg.Is<DailyAccountDifference>(d => d.Date == new LocalDate(2026, 12, 20) && d.Difference == 10m),
            Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(false, LogLevel.Warning)]
    [InlineData(true, LogLevel.Information)]
    public async Task Job_Difference_LogsOneLine(bool sourceKnown, LogLevel level)
    {
        if (sourceKnown) PleoAccountOff();
        var logger = new CapturingLogger<DailyDifferenceJob>();

        await new DailyDifferenceJob(Make(), logger).ExecuteAsync();

        logger.Entries.Should().ContainSingle().Which.Level.Should().Be(level);
    }

    [HumansFact]
    public void Job_Schedule_RunsAfterTheOtherNightlyJobs()
    {
        ((Humans.Base.Interfaces.ISectionJobs)new Section()).Jobs(Substitute.For<IServiceProvider>())
            .Should().ContainSingle(j => j.JobType == typeof(DailyDifferenceJob))
            .Which.Cron.Should().Be("50 3 * * *");
    }
}
