using System.Reflection;
using AwesomeAssertions;
using Humans.Finance.Contracts;
using Humans.Holded.Data;
using Humans.Holded.Domain;
using Humans.Holded.Mcp;
using Humans.Holded.Models;
using Humans.Holded.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.Holded.Tests.Mcp;

public sealed class HoldedSyncToolTests
{
    private static readonly Instant FixedNow = Instant.FromUtc(2026, 12, 2, 12, 0);

    private readonly Repository _repo =
        new(new TestDbContextFactory<HoldedDbContext>(TestDbOptions.InMemory<HoldedDbContext>()));

    private HoldedSyncTool CreateTool()
    {
        var client = Substitute.For<IHoldedClient>();
        client.IsConfigured.Returns(true);
        var callLog = Substitute.For<IHoldedCallLog>();
        callLog.DrainAll().Returns([]);
        return new HoldedSyncTool(new Service(_repo, client, callLog, new FakeClock(FixedNow),
            Options.Create(new HoldedSectionOptions()), NullLogger<Service>.Instance, FixedOrgTimeZone.Madrid));
    }

    [HumansFact]
    public void Tool_AnyCaller_NeedsFinanceManage() =>
        typeof(HoldedSyncTool).GetCustomAttribute<AuthorizeAttribute>()!.Policy.Should().Be(FinancePolicies.Manage);

    [HumansFact]
    public async Task Get_FailedMirror_KeepsLastSyncWithMaskedError()
    {
        var state = await _repo.GetOrCreateSyncStateAsync(HoldedSyncKind.Contacts);
        state.LastSyncAt = FixedNow;
        state.LastCount = 12;
        state.SyncStatus = HoldedSyncStatus.Error;
        state.LastError = "Rejected ES9121000418450200051332";
        await _repo.SaveSyncStateAsync(state);

        var view = await CreateTool().GetAsync(Xunit.TestContext.Current.CancellationToken);

        var row = view.Mirrors.Should().ContainSingle().Which;
        row.Should().Match<HoldedSyncRow>(r =>
            r.Mirror == "Contacts" && r.Status == "Error" && r.LastSync == "2026-12-02T12:00:00Z" && r.Count == 12);
        row.Error.Should().StartWith("Rejected ").And.NotContain("ES9121000418450200051332");
        view.Configured.Should().BeTrue();
    }

    [HumansFact]
    public async Task Get_SeveralMirrors_OrdersByKind()
    {
        var admin = Substitute.For<IHoldedAdminService>();
        admin.GetSummaryAsync(Arg.Any<CancellationToken>()).Returns(new HoldedSummary(true, null, 2000,
            [Row("PurchaseDocs"), Row("Ledger"), Row("BankMovements · t1"), Row("Contacts")], 0, 0, 0, 0, 1));

        var view = await new HoldedSyncTool(admin).GetAsync(Xunit.TestContext.Current.CancellationToken);

        view.Mirrors.Select(m => m.Mirror).Should().Equal("BankMovements · t1", "Contacts", "Ledger", "PurchaseDocs");
        view.Mirrors.Should().AllSatisfy(m => m.LastSync.Should().BeNull());
    }

    private static HoldedSyncStateRow Row(string kind) => new(kind, "Idle", null, null, 0);
}
