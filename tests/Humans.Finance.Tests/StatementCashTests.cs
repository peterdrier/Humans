using AwesomeAssertions;
using Humans.Finance.Services;
using Humans.Holded.Contracts;
using NodaTime;
using Xunit;

namespace Humans.Finance.Tests;

public class StatementCashTests
{
    [HumansTheory]
    [InlineData(44100001, false)]
    [InlineData(56999999, false)]
    [InlineData(57000000, true)]
    [InlineData(57699999, true)]
    [InlineData(57700000, false)]
    [InlineData(5720000, false)]
    [InlineData(572000000, false)]
    public void IsCash_UsesTreasuryPrefixes(int account, bool cash)
    {
        StatementCash.IsCash(account).Should().Be(cash);
    }

    [HumansFact]
    public void Classify_NoncashGrantAward_ReturnsNothing()
    {
        Classify((47080000, 50m), (94000000, -50m)).Should().BeEmpty();
    }

    [HumansFact]
    public void Classify_BankTransfer_ReturnsNothing()
    {
        Classify((57200000, 50m), (57600000, -50m)).Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(44100001, 50, nameof(CashActivity.Operating))]
    [InlineData(44100001, -50, nameof(CashActivity.Operating))]
    [InlineData(40000001, -60, nameof(CashActivity.Operating))]
    [InlineData(62600000, 60, nameof(CashActivity.Operating))]
    [InlineData(74000000, 60, nameof(CashActivity.Operating))]
    [InlineData(74700000, 50, nameof(CashActivity.Operating))]
    [InlineData(74800000, 60, nameof(CashActivity.Operating))]
    [InlineData(66900000, -4, nameof(CashActivity.Operating))]
    [InlineData(76900000, 1, nameof(CashActivity.Operating))]
    [InlineData(13000000, 60, nameof(CashActivity.Financing))]
    [InlineData(94200000, 60, nameof(CashActivity.Financing))]
    [InlineData(10100000, 60, nameof(CashActivity.Financing))]
    [InlineData(47500000, -60, nameof(CashActivity.Operating))]
    [InlineData(47510000, -60, nameof(CashActivity.Operating))]
    [InlineData(47520000, -60, nameof(CashActivity.IncomeTax))]
    [InlineData(47090000, 60, nameof(CashActivity.IncomeTax))]
    [InlineData(66200000, -60, nameof(CashActivity.InterestPaid))]
    [InlineData(76200000, 60, nameof(CashActivity.InterestReceived))]
    [InlineData(76000000, 60, nameof(CashActivity.Dividends))]
    [InlineData(52300000, -60, nameof(CashActivity.Investing))]
    [InlineData(16150000, -60, nameof(CashActivity.Investing))]
    [InlineData(54300000, 60, nameof(CashActivity.Investing))]
    [InlineData(54200000, -60, nameof(CashActivity.Investing))]
    [InlineData(55500000, 60, nameof(CashActivity.Unclassified))]
    [InlineData(47080000, 60, nameof(CashActivity.Unclassified))]
    [InlineData(52500000, -60, nameof(CashActivity.Unclassified))]
    [InlineData(76800000, 60, nameof(CashActivity.Unclassified))]
    public void Classify_DirectCounterpart_UsesItsActivity(int counterpart, int cashAmount, string expected)
    {
        var result = Classify((57200001, cashAmount), (counterpart, -cashAmount)).Should().ContainSingle().Subject;
        result.Should().Be((Enum.Parse<CashActivity>(expected), cashAmount));
    }

    [HumansFact]
    public void Classify_StripePayoutLessFees_ReturnsNetOperating()
    {
        Classify((57200001, 95m), (44100001, -100m), (62600000, 5m))
            .Should().Equal((CashActivity.Operating, 95m));
    }

    [HumansTheory]
    [InlineData(1)]
    [InlineData(-1)]
    public void Classify_LoanRepayment_SplitsInterest(int direction)
    {
        Classify((57200001, -105.25m * direction), (52000000, 100m * direction), (52700000, 5.25m * direction))
            .Should().BeEquivalentTo(new[] { (CashActivity.Financing, -100m * direction),
                (CashActivity.InterestPaid, -5.25m * direction) });
    }

    [HumansFact]
    public void Classify_PartlyPaidAsset_UsesCashPortion()
    {
        Classify((57200001, -31m), (21700000, 100m), (47200000, 21m), (52300000, -90m))
            .Should().Equal((CashActivity.Investing, -31m));
    }

    [HumansFact]
    public void Classify_AssetSale_UsesCashProceeds()
    {
        Classify((57200001, 121m), (21700000, -120m), (28100000, 45m), (77100000, -25m), (47700000, -21m))
            .Should().Equal((CashActivity.Investing, 121m));
    }

    [HumansFact]
    public void Classify_PairedDepreciation_LeavesCashActivity()
    {
        Classify((57200001, -25m), (62900000, 25m), (68100000, 80m), (28100000, -80m))
            .Should().Equal((CashActivity.Operating, -25m));
    }

    [HumansFact]
    public void Classify_UnpairedDepreciation_ReportsUnclassified()
    {
        Classify((57200001, -40m), (62900000, 25m), (68100000, 15m), (28000000, -80m), (28000001, 80m))
            .Should().Equal((CashActivity.Unclassified, -40m));
    }

    [HumansFact]
    public void Classify_ForeignBalanceRevaluation_ReturnsExchangeEffect()
    {
        Classify((57300001, 11m), (76800000, -11m)).Should().Equal((CashActivity.Exchange, 11m));
    }

    [HumansFact]
    public void Classify_ForeignCashTransfer_ReturnsOnlyExchangeEffect()
    {
        Classify((57200001, 90m), (57300001, -100m), (66800000, 10m))
            .Should().Equal((CashActivity.Exchange, -10m));
    }

    [HumansFact]
    public void Classify_ForeignSupplierSettlement_UsesActualPayment()
    {
        Classify((57200001, -90m), (40000001, 100m), (76800000, -10m))
            .Should().Equal((CashActivity.Operating, -90m));
    }

    [HumansFact]
    public void Classify_UnknownCounterpart_ReportsWholeCashDelta()
    {
        Classify((57200001, 70m), (70500000, -50m), (99900000, -20m))
            .Should().Equal((CashActivity.Unclassified, 70m));
    }

    [HumansFact]
    public void Classify_MixedSources_ReportsUnclassified()
    {
        Classify((57200001, -20m), (21700000, 100m), (17000000, -80m))
            .Should().Equal((CashActivity.Unclassified, -20m));
    }

    [HumansFact]
    public void Classify_OffsettingCash_ReportsZeroUnclassified()
    {
        Classify((57200001, 50m), (57200002, -50m), (17000000, -50m), (62600000, 50m))
            .Should().Equal((CashActivity.Unclassified, 0m));
    }

    [HumansFact]
    public void Classify_UnbalancedJournal_ReportsCashDelta()
    {
        Classify((57200001, 80m), (70500000, -70m)).Should().Equal((CashActivity.Unclassified, 80m));
    }

    private static IReadOnlyList<(CashActivity Activity, decimal Amount)> Classify(
        params (int Account, decimal Net)[] postings) => StatementCash.Classify(postings.Select((p, index) =>
        new HoldedLedgerLineInfo(1, index, p.Account, Instant.FromUtc(2026, 6, 1, 0, 0), "entry", null,
            Math.Max(0m, p.Net), Math.Max(0m, -p.Net))).ToList());
}
