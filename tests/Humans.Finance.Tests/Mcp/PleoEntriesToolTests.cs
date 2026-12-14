using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Finance.Data;
using Humans.Finance.Domain;
using Humans.Finance.Mcp;
using Humans.Finance.Services;
using Humans.Holded.Contracts;
using Humans.Pleo.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using Xunit;

namespace Humans.Finance.Tests.Mcp;

public sealed class PleoEntriesToolTests
{
    private const int Food = 62900001;
    private const string Iban = "ES9121000418450200051332";
    private static readonly FakeClock Clock = new(Instant.FromUtc(2026, 11, 5, 12, 0));

    private readonly IPleoService _pleo = Substitute.For<IPleoService>();
    private readonly IHoldedService _holded = TestContacts.Holded();
    private readonly IFinanceRepository _repo = Substitute.For<IFinanceRepository>();

    public PleoEntriesToolTests()
    {
        // Wallet 118 = Holded 80 + not booked 38 (-5 and -7 spend, an unmatched 50 load).
        _pleo.GetSettledEntriesAsync(default, default).ReturnsForAnyArgs([
            Entry("s1", -20m, 2026, 6, 10),
            Entry("s2", -5m, 2026, 6, 11, merchant: "Refund to " + Iban),
            Entry("s3", -7m, 2025, 3, 1),
            Entry("t1", 100m, 2026, 6, 1, family: "WALLET"),
            Entry("t2", 50m, 2026, 6, 2, family: "WALLET"),
        ]);
        _pleo.GetWalletBalanceAsync(default).ReturnsForAnyArgs(new PleoWalletBalance(118m, Clock.GetCurrentInstant()));
        _holded.GetLedgerLinesAsync(PleoBooking.PleoTreasury, Arg.Any<CancellationToken>())
            .Returns([new HoldedLedgerLineInfo(7, 1, PleoBooking.PleoTreasury, Day(2026, 6, 1), "entry", "Sabadell", 100m, 0m)]);
        _holded.GetLedgerLinesAsync(PleoBooking.SabadellTreasury, Arg.Any<CancellationToken>())
            .Returns([new HoldedLedgerLineInfo(7, 2, PleoBooking.SabadellTreasury, Day(2026, 6, 1), "entry", "Pleo", 0m, 100m)]);
        _holded.GetLedgerLinesAsync(Food, Arg.Any<CancellationToken>()).Returns([]);
        _holded.GetChartAsync(Arg.Any<CancellationToken>()).Returns([new HoldedChartAccountInfo(Food, "Comida", null, false, 0m)]);
        _holded.GetPurchaseDocumentsAsync(Arg.Any<CancellationToken>()).Returns(new HoldedPurchaseDocMirror(null, "Idle", null, 0, null,
        [
            new HoldedPurchaseDocInfo("doc-s1", PleoBooking.Number("s1"), "Pleo card purchases", "c", null,
                new LocalDate(2026, 6, 10), 20m, true, null, [], null, "https://app.holded.com/doc-s1", 0m),
        ]));
        _holded.GetAccountBalancesAsync(Arg.Any<CancellationToken>())
            .Returns(new Dictionary<int, decimal> { [PleoBooking.PleoTreasury] = 80m });
        _repo.GetSettingsAsync().ReturnsForAnyArgs(new FinanceSettings());
        _repo.GetPleoBookingClaimsAsync().ReturnsForAnyArgs(new HashSet<string>(StringComparer.Ordinal));
        _repo.GetPleoReceiptUploadsAsync().ReturnsForAnyArgs(new List<PleoReceiptUpload>());
    }

    private static Instant Day(int year, int month, int day) =>
        new LocalDate(year, month, day).AtStartOfDayInZone(FixedOrgTimeZone.Madrid.Zone).ToInstant();

    private static PleoEntryInfo Entry(
        string id, decimal amount, int year, int month, int day, string family = "CARD_PURCHASE",
        string merchant = "MAKRO") =>
        new(id, family, "COMPLETED", Day(year, month, day).Plus(Duration.FromHours(12)), amount,
            string.Equals(family, "WALLET", StringComparison.Ordinal) ? null : merchant, "cat", "62900001", false, null, null, ["r1", "r2"]);

    private PleoEntriesTool CreateTool() => new(
        new PleoBooking(FixedOrgTimeZone.Madrid, _pleo, _holded, Substitute.For<IHoldedWrite>(), _repo,
            Substitute.For<IAuditLogService>(), new PleoBookingState(), TestFinanceCaller.Create(new()), Clock,
            NullLogger<PleoBooking>.Instance),
        Clock, FixedOrgTimeZone.Madrid);

    [HumansFact]
    public async Task List_Unfiltered_TiesWalletToHolded()
    {
        var view = await CreateTool().ListAsync(ct: TestContext.Current.CancellationToken);

        view.Year.Should().Be(2026);
        view.NotBooked.Should().Be("38.00");
        view.Difference.Should().Be("38.00");
        view.Unexplained.Should().Be("0.00");
        view.Entries.Select(r => (r.Id, r.Status, r.Amount)).Should().Equal(
            ("t1", "TopUp", "100.00"), ("t2", "TopUp", "50.00"), ("s1", "Booked", "-20.00"), ("s2", "Ready", "-5.00"),
            (FinanceTool.Total, null, "125.00"));
        view.Entries[0].LedgerEntry.Should().Be(7);
        view.Entries[1].LedgerEntry.Should().BeNull();
        view.Entries[2].Purchase.Should().Be("doc-s1");
        view.Entries[3].Merchant.Should().Be("Refund to ES91****332");
    }

    [HumansTheory]
    [InlineData("booked", "s1", "-20.00")]
    [InlineData("NOT_BOOKED", "s2", "-5.00")]
    [InlineData("top_up", "t1,t2", "150.00")]
    public async Task List_Status_KeepsOnlyThoseRows(string status, string ids, string total)
    {
        var view = await CreateTool().ListAsync(status: status, ct: TestContext.Current.CancellationToken);

        view.Entries.SkipLast(1).Select(r => r.Id).Should().Equal(ids.Split(','));
        view.Entries[^1].Amount.Should().Be(total);
        view.NotBooked.Should().Be("38.00");
    }

    [HumansFact]
    public async Task List_PastYear_NarrowsRowsNotHeader()
    {
        var view = await CreateTool().ListAsync(year: 2025, ct: TestContext.Current.CancellationToken);

        view.Entries.Select(r => (r.Id, r.Amount)).Should().Equal(("s3", "-7.00"), (FinanceTool.Total, "-7.00"));
        view.Unexplained.Should().Be("0.00");
    }

    [HumansFact]
    public async Task List_UnknownStatus_Throws()
    {
        var act = () => CreateTool().ListAsync(status: "failed", ct: TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<McpException>()).Which.Message.Should().Be(PleoEntriesTool.StatusError);
    }
}
