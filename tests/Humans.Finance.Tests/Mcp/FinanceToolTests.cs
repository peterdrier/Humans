using System.Reflection;
using System.Text.Json;
using AwesomeAssertions;
using Humans.Finance.Contracts;
using Humans.Finance.Mcp;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using Xunit;

namespace Humans.Finance.Tests.Mcp;

public sealed class FinanceToolTests
{
    private const string Iban = "ES9121000418450200051332";
    private static readonly FakeClock Clock = new(Instant.FromUtc(2026, 11, 5, 12, 0));

    private readonly IFinanceService _finance = Substitute.For<IFinanceService>();

    private readonly IUserService _users = Substitute.For<IUserService>();

    public FinanceToolTests() =>
        _users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<IEnumerable<Guid>>().Distinct()
                .ToDictionary(id => id, id => UserFixtures.MakeUserInfo(id, displayName: "Sparkle")));

    private FinanceTool CreateTool() => new(_finance, _users, Clock, FixedOrgTimeZone.Madrid);

    private static SepaPayoutTransferRow Transfer(
        string file, int account, decimal amount, Instant generatedAt, Instant? bookedAt = null,
        Instant? withdrawnAt = null, Instant? reconciledAt = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), file, generatedAt, Guid.NewGuid(), Guid.NewGuid(), account, "c",
            "Ana Legal", "ES91****332", amount, bookedAt, null, bookedAt is null ? null : "mv-1", reconciledAt, null, null,
            null, WithdrawnAt: withdrawnAt);

    [HumansTheory]
    [InlineData(typeof(FinanceTool))]
    [InlineData(typeof(PleoEntriesTool))]
    public void Tool_AnyCaller_NeedsFinanceRead(Type tool) =>
        tool.GetCustomAttribute<AuthorizeAttribute>()!.Policy.Should().Be(FinancePolicies.Read);

    [HumansFact]
    public async Task SepaTransfers_EachState_MapsStatus()
    {
        var at = Instant.FromUtc(2026, 5, 1, 9, 0);
        _finance.GetSepaTransfersAsync(default).ReturnsForAnyArgs(([
            Transfer("f1", 40000001, 10m, at, bookedAt: at, reconciledAt: at),
            Transfer("f1", 40000002, 20m, at, bookedAt: at),
            Transfer("f1", 40000003, 30m, at, withdrawnAt: at),
            Transfer("f1", 40000004, 40m, at),
        ], null));

        var view = await CreateTool().SepaTransfersAsync(ct: TestContext.Current.CancellationToken);

        view.Transfers.SkipLast(1).Select(t => (t.Status, t.Reconciled)).Should().Equal(
            ("booked", "yes"), ("booked", "pending"), ("withdrawn", null), ("open", null));
    }

    [HumansFact]
    public async Task SepaTransfers_Payee_ShowsBurnerNameWithLegalName()
    {
        _finance.GetSepaTransfersAsync(default).ReturnsForAnyArgs(([
            Transfer("f1", 40000001, 10m, Instant.FromUtc(2026, 5, 1, 9, 0)),
        ], null));

        var view = await CreateTool().SepaTransfersAsync(ct: TestContext.Current.CancellationToken);

        view.Transfers[0].Member.Should().Be("Sparkle");
        view.Transfers[0].Payee.Should().Be("Ana Legal");
    }

    [HumansFact]
    public async Task SepaTransfers_Year_TotalsThatYearOnly()
    {
        _finance.GetSepaTransfersAsync(default).ReturnsForAnyArgs(([
            Transfer("older", 40000004, 5m, Instant.FromUtc(2025, 6, 1, 9, 0)),
            Transfer("old", 40000001, 99m, Instant.FromUtc(2025, 12, 31, 23, 30)),
            Transfer("new", 40000002, 12.5m, Instant.FromUtc(2026, 3, 1, 9, 0)),
            Transfer("newer", 40000003, 7.25m, Instant.FromUtc(2026, 4, 1, 9, 0)),
        ], null));

        var view = await CreateTool().SepaTransfersAsync(ct: TestContext.Current.CancellationToken);

        view.Transfers.Select(t => (t.File, t.Amount)).Should().Equal(
            ("newer", "7.25"), ("new", "12.50"), ("old", "99.00"), (FinanceTool.Total, "118.75"));
    }

    [HumansFact]
    public async Task ExpenseRecon_Lines_KeepsOnlyProblemsWithTotal()
    {
        ExpenseReconLine Line(ExpenseReconLineStatus status, decimal expected, decimal excess) => new(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Ana", "Taxi", expected, new LocalDate(2026, 3, 1),
            "Pushed", status, null, 40000001, 12, null, [], excess);
        _finance.GetExpenseReconAsync(2026, Arg.Any<CancellationToken>()).Returns(new ExpenseReconReport(
            2026, null, null, [2026],
            [
                Line(ExpenseReconLineStatus.Booked, 1m, 0m),
                Line(ExpenseReconLineStatus.Missing, 10m, 0m),
                Line(ExpenseReconLineStatus.Duplicated, 5m, 5m),
                Line(ExpenseReconLineStatus.Pending, 100m, 0m),
            ],
            [], [], new ExpenseReconTotals(1, 4, 3, 2, 1, 5m, 0, 0)));

        var view = await CreateTool().ExpenseReconAsync(2026, TestContext.Current.CancellationToken);

        view.ProblemLines.Select(l => (l.Status, l.Expected, l.Excess)).Should().Equal(
            ("Missing", "10.00", "0.00"), ("Duplicated", "5.00", "5.00"), (null, "15.00", "5.00"));
        view.ProblemLines[^1].Member.Should().Be(FinanceTool.Total);
        view.Orphans.Should().ContainSingle().Which.Amount.Should().Be("0.00");
    }

    [HumansFact]
    public async Task CreditorLedger_ContactDetails_ShowsNameWithMaskedIban()
    {
        _finance.GetCreditorLedgerAsync(40000001, Arg.Any<CancellationToken>()).Returns(new CreditorLedger(
            40000001, -30m, 30m,
            [
                Line(Instant.FromUtc(2025, 6, 1, 10, 0), debit: 0m, credit: 50m, "Refund to " + Iban),
                Line(Instant.FromUtc(2026, 2, 1, 10, 0), debit: 20m, credit: 0m, "SEPA"),
            ],
            new CreditorContactInfo("Ana Legal", "Ana Trade", "ana@example.org", "600", null, Iban, "X1", "Calle 1")));

        var view = await CreateTool().CreditorLedgerAsync(40000001, ct: TestContext.Current.CancellationToken);

        var json = JsonSerializer.Serialize(view);
        json.Should().NotContain(Iban).And.NotContain("Ana Trade").And.NotContain("ana@example.org")
            .And.NotContain("600").And.NotContain("X1").And.NotContain("Calle");
        view.Contact.Should().Be("Ana Legal");
        view.Iban.Should().Be("ES91****332");
        view.Lines[0].Description.Should().Be("Refund to ES91****332");
    }

    [HumansFact]
    public async Task CreditorLedger_Year_TotalsThatYearsLines()
    {
        _finance.GetCreditorLedgerAsync(40000001, Arg.Any<CancellationToken>()).Returns(new CreditorLedger(
            40000001, -30m, 30m,
            [
                Line(Instant.FromUtc(2025, 6, 1, 10, 0), debit: 0m, credit: 50m, "Taxi"),
                Line(Instant.FromUtc(2026, 2, 1, 10, 0), debit: 20m, credit: 0m, "SEPA"),
            ]));

        var view = await CreateTool().CreditorLedgerAsync(40000001, 2026, TestContext.Current.CancellationToken);

        view.Lines.Select(l => (l.Date, l.Debit, l.Credit)).Should().Equal(
            ("2026-02-01", "20.00", "0.00"), (FinanceTool.Total, "20.00", "0.00"));
        view.Balance.Should().Be("-30.00");
    }

    [HumansFact]
    public async Task CreditorLedger_UnknownAccount_Throws()
    {
        var act = () => CreateTool().CreditorLedgerAsync(1, ct: TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<McpException>();
    }

    private static CreditorLedgerLine Line(Instant date, decimal debit, decimal credit, string description) => new()
    {
        EntryNumber = 1,
        Line = 1,
        Date = date,
        AccountNum = 40000001,
        Debit = debit,
        Credit = credit,
        Description = description,
    };
}
