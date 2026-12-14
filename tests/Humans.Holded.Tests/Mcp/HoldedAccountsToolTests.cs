using System.Reflection;
using AwesomeAssertions;
using Humans.Finance.Contracts;
using Humans.Holded.Data;
using Humans.Holded.Domain;
using Humans.Holded.Mcp;
using Humans.Holded.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.Holded.Tests.Mcp;

public sealed class HoldedAccountsToolTests
{
    private static readonly Instant FixedNow = Instant.FromUtc(2026, 12, 2, 12, 0);

    private readonly Repository _repo =
        new(new TestDbContextFactory<HoldedDbContext>(TestDbOptions.InMemory<HoldedDbContext>()));

    private HoldedAccountsTool CreateTool()
    {
        var client = Substitute.For<IHoldedClient>();
        client.IsConfigured.Returns(true);
        return new HoldedAccountsTool(new Service(_repo, client, Substitute.For<IHoldedCallLog>(), new FakeClock(FixedNow),
            Options.Create(new HoldedSectionOptions()), NullLogger<Service>.Instance, FixedOrgTimeZone.Madrid));
    }

    private async Task SeedAsync()
    {
        await _repo.UpsertAccountsAsync(
        [
            Account(57200001, "Bancos e instituciones de crédito c/c vista, euros", 100m),
            Account(57200002, "Caja vieja", 5m, archived: true),
            Account(41000012, "Maria Legal", -50m),
            Account(43000000, "Clientes", 0m, posted: true),
            Account(62900000, "Gastos varios", 0m),
        ], FixedNow);
        await _repo.ReplaceLedgerWindowAsync(Instant.FromUtc(2020, 1, 1, 0, 0), FixedNow, null,
            [Line(57200001, debit: 100m)], FixedNow);
    }

    private static HoldedAccount Account(int number, string name, decimal balance, bool archived = false, bool posted = false) => new()
    {
        Number = number,
        HoldedId = $"id-{number}",
        Name = name,
        Group = "x",
        Debit = posted ? 1m : balance > 0 ? balance : 0m,
        Credit = posted ? 1m : balance < 0 ? -balance : 0m,
        Balance = balance,
        Archived = archived,
        SyncedAt = FixedNow,
    };

    private static HoldedLedgerLine Line(int account, decimal debit) => new()
    {
        Id = Guid.NewGuid(),
        EntryNumber = 1,
        Line = 1,
        AccountNum = account,
        Date = FixedNow,
        Debit = debit,
        CreatedAt = FixedNow,
        LastSyncedAt = FixedNow,
    };

    [HumansFact]
    public void Tool_AnyCaller_NeedsFinanceRead() =>
        typeof(HoldedAccountsTool).GetCustomAttribute<AuthorizeAttribute>()!.Policy.Should().Be(FinancePolicies.Read);

    [HumansFact]
    public async Task List_NoAccount_HidesArchivedEmptyEndsWithTotal()
    {
        await SeedAsync();

        var view = await CreateTool().ListAsync(ct: Xunit.TestContext.Current.CancellationToken);

        view.Accounts.Select(a => a.Account).Should().Equal("41000012", "43000000", "57200001", "TOTAL");
        view.HiddenArchived.Should().Be(1);
        view.HiddenEmpty.Should().Be(1);
        view.Accounts[^1].Should().Be(new HoldedAccountBalance("TOTAL", null, "50.00", "100.00", 1, false, false));
    }

    [HumansFact]
    public async Task List_AccountPrefix_ShowsMatchesIncludingArchived()
    {
        await SeedAsync();

        var view = await CreateTool().ListAsync("572", ct: Xunit.TestContext.Current.CancellationToken);

        view.Accounts.Select(a => (a.Account, a.Archived)).Should().Equal(
            ("57200001", false), ("57200002", true), ("TOTAL", false));
    }

    [HumansFact]
    public async Task List_ContactAccount_KeepsHoldedName()
    {
        await SeedAsync();

        var view = await CreateTool().ListAsync("41000012", ct: Xunit.TestContext.Current.CancellationToken);

        view.Accounts[0].Name.Should().Be("Maria Legal");
    }

    [HumansFact]
    public async Task List_NonDigitAccount_ThrowsMcpException()
    {
        var act = () => CreateTool().ListAsync("57x", ct: Xunit.TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<McpException>();
    }
}
