using AwesomeAssertions;
using Humans.Finance.Contracts;
using Humans.Holded.Contracts;
using Humans.Workgroups.Domain;
using Humans.Workgroups.Services;
using Humans.Workgroups.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Xunit;
using Humans.Workgroups.Data;

namespace Humans.Workgroups.Tests.Services;

/// <summary>The budget allocation: amount on the register, account through Finance, never a twin.</summary>
public sealed class WorkgroupServiceBudgetTests : WorkgroupsTestHarness
{
    [HumansTheory]
    [InlineData(false, "0.001", "two decimal places")]
    [InlineData(true, "0.001", "two decimal places")]
    [InlineData(false, "1.005", "two decimal places")]
    [InlineData(true, "1.005", "two decimal places")]
    [InlineData(false, "0", null)]
    [InlineData(true, "0", null)]
    [InlineData(false, "1.2300", null)]
    [InlineData(true, "1.2300", null)]
    [InlineData(false, "9999999999999999.99", null)]
    [InlineData(true, "9999999999999999.99", null)]
    [InlineData(false, "10000000000000000.00", "too large")]
    [InlineData(true, "10000000000000000.00", "too large")]
    [InlineData(false, "79228162514264337593543950335", "too large")]
    [InlineData(true, "79228162514264337593543950335", "too large")]
    public async Task BudgetAmounts_MustFitStorage_BeforeCreatingAccountsOrWriting(bool bootstrap, string rawAmount, string? refusalFragment)
    {
        var amount = decimal.Parse(rawAmount, System.Globalization.CultureInfo.InvariantCulture);
        var invalid = refusalFragment is not null;
        var actor = SeedUser("Secretary");
        var coordinator = SeedUser("Coordinator");
        var group = bootstrap ? null : await SeedWorkgroupAsync();
        var service = NewService();
        WorkgroupRefusal? refusal;
        if (bootstrap)
            refusal = (await service.As(Caller, actor).RegisterExistingAsync(new WorkgroupBootstrap(
                new WorkgroupApplication("Budget group", "Purpose", "A report", WorkgroupDeliverableKind.Report,
                    WorkgroupAudience.Board, null, null, null), coordinator, Clock.GetCurrentInstant(),
                new WorkgroupBudgetSave(amount, null)))).Refusal;
        else
            refusal = (await service.As(Caller, actor).SetBudgetAsync(group!.Id, new WorkgroupBudgetSave(amount, null))).Refusal;

        await using var db = OpenContext();
        if (invalid)
        {
            refusal.Should().NotBeNull();
            refusal.IsOperatorMessage.Should().BeTrue();
            refusal.Key.Should().Contain(refusalFragment!);
            Finance.ReceivedCalls().Should().BeEmpty();
            GoogleSync.ReceivedCalls().Should().BeEmpty();
            AuditLog.ReceivedCalls().Should().BeEmpty();
            NotificationCalls().Should().BeEmpty();
            Email.ReceivedCalls().Should().BeEmpty();
            (await db.Workgroups.CountAsync()).Should().Be(bootstrap ? 0 : 1);
            if (!bootstrap) (await db.Workgroups.SingleAsync()).BudgetAmount.Should().BeNull();
            (await db.LogEntries.CountAsync()).Should().Be(0);
        }
        else
        {
            refusal.Should().BeNull();
            (await db.Workgroups.SingleAsync()).BudgetAmount.Should().Be(amount);
            await Finance.Received(1).CreateOrLinkExpenseAccountAsync(Arg.Any<string>(), null, Arg.Any<CancellationToken>());
        }
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SetBudget_AccountResolutionSurvivesRequestCancellation(bool linkExisting)
    {
        var group = await SeedWorkgroupAsync();
        var actor = group.Members.Single().UserId;
        using var cancellation = new CancellationTokenSource();
        int? requested = linkExisting ? 62900170 : null;
        Finance.CreateOrLinkExpenseAccountAsync(Arg.Any<string>(), requested, Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                await cancellation.CancelAsync();
                return new ExpenseAccountRef(62900170, "account", "Workgroups", !linkExisting);
            });

        var result = (await NewService().As(Caller, actor).SetBudgetAsync(group.Id, new WorkgroupBudgetSave(100m, requested), cancellation.Token)).Value;

        result!.Created.Should().Be(!linkExisting);
        await Finance.Received(1).CreateOrLinkExpenseAccountAsync(Arg.Any<string>(), requested, CancellationToken.None);
        await using var db = OpenContext();
        var saved = (await db.Workgroups.FindAsync([group.Id]))!;
        saved.BudgetAmount.Should().Be(100m);
        saved.HoldedAccountId.Should().Be("account");
        (await db.LogEntries.CountAsync(e => e.WorkgroupId == group.Id && e.Kind == WorkgroupLogKind.BudgetSet)).Should().Be(1);
        AuditLog.ReceivedCalls().Should().ContainSingle();
    }

    [HumansFact]
    public async Task SetBudget_ExistingBindingFinishesLogAfterRequestCancellation()
    {
        var group = await SeedWorkgroupAsync();
        await BindAsync(group.Id, 62900160, "account", 100m);
        using var cancellation = new CancellationTokenSource();
        var real = new WorkgroupRepository(DbFactory);
        var repository = Substitute.For<IWorkgroupRepository>();
        repository.GetWorkgroupAsync(group.Id, Arg.Any<CancellationToken>())
            .Returns(c => real.GetWorkgroupAsync(group.Id, c.Arg<CancellationToken>()));
        repository.UpdateWorkgroupAsync(Arg.Any<Workgroup>(), Arg.Any<CancellationToken>(),
                Arg.Any<IReadOnlyList<WorkgroupLogEntry>?>(), Arg.Any<IReadOnlyList<WorkgroupMember>?>())
            .Returns(async c =>
            {
                c.Arg<CancellationToken>().Should().Be(cancellation.Token);
                await real.UpdateWorkgroupAsync(c.Arg<Workgroup>(), c.Arg<CancellationToken>(),
                    c.Arg<IReadOnlyList<WorkgroupLogEntry>?>(), c.Arg<IReadOnlyList<WorkgroupMember>?>());
                await cancellation.CancelAsync();
            });
        repository.AddLogEntryAsync(Arg.Any<WorkgroupLogEntry>(), Arg.Any<CancellationToken>())
            .Returns(c => real.AddLogEntryAsync(c.Arg<WorkgroupLogEntry>(), c.Arg<CancellationToken>()));

        await NewService(repository).As(Caller, group.Members.Single().UserId).SetBudgetAsync(group.Id, new WorkgroupBudgetSave(200m, null), cancellation.Token);

        await using var db = OpenContext();
        (await db.Workgroups.FindAsync([group.Id]))!.BudgetAmount.Should().Be(200m);
        (await db.LogEntries.CountAsync(e => e.WorkgroupId == group.Id && e.Kind == WorkgroupLogKind.BudgetSet)).Should().Be(1);
        await repository.DidNotReceive().AddLogEntryAsync(Arg.Any<WorkgroupLogEntry>(), cancellation.Token);
        await Finance.DidNotReceive().CreateOrLinkExpenseAccountAsync(Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>());
        AuditLog.ReceivedCalls().Should().ContainSingle();
    }

    [HumansFact]
    public async Task SetBudget_FirstTime_CreatesGroupNamedAccount()
    {
        var workgroup = await SeedWorkgroupAsync(name: "ALM 2027");
        var secretary = SeedUser("Secretary");

        var result = (await NewService().As(Caller, secretary).SetBudgetAsync(workgroup.Id, new WorkgroupBudgetSave(1500m, null))).Value;

        await Finance.Received(1).CreateOrLinkExpenseAccountAsync("Workgroups / ALM 2027", null, Arg.Any<CancellationToken>());
        result!.Created.Should().BeTrue();
        await using var ctx = OpenContext();
        var reloaded = await ctx.Workgroups.Include(w => w.LogEntries).SingleAsync(w => w.Id == workgroup.Id);
        reloaded.BudgetAmount.Should().Be(1500m);
        reloaded.HoldedAccountNumber.Should().Be(62900150);
        reloaded.HoldedAccountId.Should().Be("acc-62900150");
        reloaded.LogEntries.Should().ContainSingle(e => e.Kind == WorkgroupLogKind.BudgetSet);
        await AuditLog.Received(1).LogAsync(WorkgroupsAuditActions.WorkgroupBudgetSet, Arg.Any<string>(), workgroup.Id,
            Arg.Is<string>(d => d.Contains("1500") && d.Contains("62900150")), secretary,
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task SetBudget_AccountAlreadyBound_ChangesAmountOnly()
    {
        var workgroup = await SeedWorkgroupAsync();
        await BindAsync(workgroup.Id, 62900160, "acc-160", 100m);

        await NewService().As(Caller, SeedUser()).SetBudgetAsync(workgroup.Id, new WorkgroupBudgetSave(250m, null));

        await Finance.DidNotReceive().CreateOrLinkExpenseAccountAsync(Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>());
        await using var ctx = OpenContext();
        var reloaded = await ctx.Workgroups.SingleAsync(w => w.Id == workgroup.Id);
        reloaded.BudgetAmount.Should().Be(250m);
        reloaded.HoldedAccountNumber.Should().Be(62900160);
    }

    [HumansFact]
    public async Task SetBudget_ClearingKeepsTheAccountBinding()
    {
        var workgroup = await SeedWorkgroupAsync();
        await BindAsync(workgroup.Id, 62900160, "acc-160", 100m);

        await NewService().As(Caller, SeedUser()).SetBudgetAsync(workgroup.Id, new WorkgroupBudgetSave(null, null));

        await using var ctx = OpenContext();
        var reloaded = await ctx.Workgroups.SingleAsync(w => w.Id == workgroup.Id);
        reloaded.BudgetAmount.Should().BeNull();
        reloaded.HoldedAccountNumber.Should().Be(62900160);
        reloaded.HoldedAccountId.Should().Be("acc-160");
    }

    [HumansFact]
    public async Task SetBudget_LinkExisting_RebindsToThatAccount()
    {
        var workgroup = await SeedWorkgroupAsync();
        await BindAsync(workgroup.Id, 62900160, "acc-160", 100m);

        await NewService().As(Caller, SeedUser()).SetBudgetAsync(workgroup.Id, new WorkgroupBudgetSave(100m, 62900170));

        await Finance.Received(1).CreateOrLinkExpenseAccountAsync(Arg.Any<string>(), 62900170, Arg.Any<CancellationToken>());
        await using var ctx = OpenContext();
        var reloaded = await ctx.Workgroups.SingleAsync(w => w.Id == workgroup.Id);
        reloaded.HoldedAccountNumber.Should().Be(62900170);
        reloaded.HoldedAccountId.Should().Be("acc-62900170");
    }

    [HumansFact]
    public async Task SetBudget_NegativeAmount_ReturnsARefusal()
    {
        var workgroup = await SeedWorkgroupAsync();

        var act = () => NewService().As(Caller, SeedUser()).SetBudgetAsync(workgroup.Id, new WorkgroupBudgetSave(-1m, null));

        (await act()).Refusal!.Key.Should().Be(WorkgroupErrorKeys.BudgetNegative);
    }

    [HumansTheory]
    [InlineData(nameof(WorkgroupStatus.Refused))]
    [InlineData(nameof(WorkgroupStatus.Withdrawn))]
    public async Task SetBudget_OnRefusedOrWithdrawn_ReturnsARefusal(string statusName)
    {
        var workgroup = await SeedWorkgroupAsync(status: Enum.Parse<WorkgroupStatus>(statusName));

        var act = () => NewService().As(Caller, SeedUser()).SetBudgetAsync(workgroup.Id, new WorkgroupBudgetSave(10m, null));

        (await act()).Refusal!.Key.Should().Be(WorkgroupErrorKeys.WrongStatus);
    }

    [HumansFact]
    public async Task SetBudget_FinanceFails_WritesNothing()
    {
        var workgroup = await SeedWorkgroupAsync();
        Finance.CreateOrLinkExpenseAccountAsync(Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns<ExpenseAccountRef>(_ => throw new InvalidOperationException("Holded has no expense account 1."));

        var act = () => NewService().As(Caller, SeedUser()).SetBudgetAsync(workgroup.Id, new WorkgroupBudgetSave(10m, 1));

        (await act()).Refusal!.Key.Should().Be(WorkgroupErrorKeys.BudgetAccountFailed);
        await using var ctx = OpenContext();
        var reloaded = await ctx.Workgroups.SingleAsync(w => w.Id == workgroup.Id);
        reloaded.BudgetAmount.Should().BeNull();
        reloaded.HoldedAccountNumber.Should().BeNull();
    }

    [HumansFact]
    public async Task ListExpenseAccounts_UsesActiveExpenseAccountsFromTheMirror()
    {
        var expense = new HoldedChartAccountInfo(62900007, "Sound", null, false, 0m);
        Holded.GetChartAsync().Returns(Task.FromResult<IReadOnlyList<HoldedChartAccountInfo>>(
        [
            new(57200001, "Bank", null, false, 0m),
            new(59999999, "Below expenses", null, false, 0m),
            expense,
            new(62900008, "Archived expense", null, true, 0m),
            new(70000000, "Income", null, false, 0m),
        ]));

        (await NewService().ListExpenseAccountsAsync()).Should().Equal(expense);
        await Holded.Received(1).GetChartAsync();
    }

    [HumansFact]
    public async Task ListExpenseAccounts_MirrorFails_PropagatesTheFailure()
    {
        var failure = new InvalidOperationException("Mirror unavailable");
        Holded.GetChartAsync(Arg.Any<CancellationToken>())
            .Returns<IReadOnlyList<HoldedChartAccountInfo>>(_ => throw failure);

        var read = () => NewService().ListExpenseAccountsAsync();

        (await read.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
    }

    [HumansFact]
    public async Task Close_RetiresTheAccount()
    {
        var workgroup = await SeedWorkgroupAsync();
        await BindAsync(workgroup.Id, 62900160, "acc-160", 100m);

        await NewService().As(Caller, SeedUser("Secretary")).CloseAsync(workgroup.Id, "Quiet for months");

        await Finance.Received(1).SetExpenseAccountActiveAsync(62900160, false, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task MarkDone_RetiresTheAccount()
    {
        var coordinator = SeedUser("Coordinator");
        var workgroup = await SeedWorkgroupAsync(coordinatorUserId: coordinator);
        await BindAsync(workgroup.Id, 62900160, "acc-160", 100m);

        await NewService().As(Caller, coordinator).MarkDoneAsync(workgroup.Id, WorkgroupDormantReason.Delivered);

        await Finance.Received(1).SetExpenseAccountActiveAsync(62900160, false, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Withdraw_RetiresTheAccount()
    {
        var workgroup = await SeedWorkgroupAsync();
        await BindAsync(workgroup.Id, 62900160, "acc-160", 100m);

        await NewService().As(Caller, SeedUser("Secretary")).WithdrawAsync(workgroup.Id, "Wrong register");

        await Finance.Received(1).SetExpenseAccountActiveAsync(62900160, false, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Reactivate_RestoresTheAccount()
    {
        var workgroup = await SeedWorkgroupAsync(status: WorkgroupStatus.Dormant, dormantReason: WorkgroupDormantReason.Quiet);
        await BindAsync(workgroup.Id, 62900160, "acc-160", 100m);

        await NewService().As(Caller, SeedUser("Secretary")).ReactivateAsync(workgroup.Id);

        await Finance.Received(1).SetExpenseAccountActiveAsync(62900160, true, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Close_NoAccountBound_DoesNotCallFinance()
    {
        var workgroup = await SeedWorkgroupAsync();

        await NewService().As(Caller, SeedUser("Secretary")).CloseAsync(workgroup.Id, "Quiet");

        await Finance.DidNotReceive().SetExpenseAccountActiveAsync(Arg.Any<int>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Close_FinanceThrows_StillEndsTheGroup()
    {
        var workgroup = await SeedWorkgroupAsync();
        await BindAsync(workgroup.Id, 62900160, "acc-160", 100m);
        Finance.SetExpenseAccountActiveAsync(Arg.Any<int>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(_ => throw new HttpRequestException("Holded down"));

        await NewService().As(Caller, SeedUser("Secretary")).CloseAsync(workgroup.Id, "Quiet");

        await using var ctx = OpenContext();
        (await ctx.Workgroups.SingleAsync(w => w.Id == workgroup.Id)).Status.Should().Be(WorkgroupStatus.Dormant);
        Logger.Entries.Should().Contain(e => e.Level == Microsoft.Extensions.Logging.LogLevel.Error);
    }

    private async Task BindAsync(Guid workgroupId, int accountNum, string accountId, decimal amount)
    {
        var w = await Db.Workgroups.SingleAsync(x => x.Id == workgroupId);
        w.BudgetAmount = amount;
        w.HoldedAccountNumber = accountNum;
        w.HoldedAccountId = accountId;
        await Db.SaveChangesAsync();
    }
}
