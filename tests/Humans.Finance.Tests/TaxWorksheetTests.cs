using AwesomeAssertions;
using Humans.Finance.Models;
using Humans.Finance.Services;
using Humans.Holded.Contracts;
using NodaTime;
using Xunit;

namespace Humans.Finance.Tests;

public class TaxWorksheetTests
{
    private static readonly DateTimeZone Madrid = DateTimeZoneProviders.Tzdb["Europe/Madrid"];
    private readonly List<HoldedLedgerLineInfo> _journal = [];
    private static readonly LocalDate Day = new(2026, 8, 1);

    // Fixture amounts are debit-positive. Require known balanced entries before testing the worksheet.
    private void Post(int entry, params (int Account, decimal Debit)[] legs) => Post(entry, Day, null, legs);

    private void Post(int entry, LocalDate day, string? marker, params (int Account, decimal Debit)[] legs)
    {
        legs.Sum(l => l.Debit).Should().Be(0);
        _journal.AddRange(legs.Select((leg, index) => new HoldedLedgerLineInfo(entry, index + 1,
            leg.Account, day.AtStartOfDayInZone(Madrid).ToInstant(), null, marker,
            Math.Max(0, leg.Debit), Math.Max(0, -leg.Debit))));
    }

    private TaxFormsVm Build(bool annual = false, int year = 2026)
    {
        var from = new LocalDate(year, annual ? 1 : 7, 1);
        var to = new LocalDate(year, annual ? 12 : 9, annual ? 31 : 30);
        return TaxWorksheet.Build(new(year, annual ? 0 : 3, year, from, to, to, null, null, [], [], [], []),
            _journal, [47700000, 47200000, 47510000], Madrid);
    }

    [HumansFact]
    public void Build_SettledQuarter_NetsCorrectionsOnce()
    {
        Post(1, (43000000, 1210), (70500000, -1000), (47700000, -210));
        Post(2, (43000000, -121), (70500000, 100), (47700000, 21));
        Post(3, (62900000, 200), (47200000, 42), (41000000, -242));
        Post(4, (62900000, -100), (47200000, -21), (41000000, 121));
        Post(5, (47700000, 189), (47200000, -21), (47500000, -168));
        Post(6, (47500000, 168), (57200001, -168));

        var report = Build();

        report.Boxes.Select(b => b.Amount).Should().Equal(189m, 21m, 168m, 0m);
        report.Breakdown.Single(b => string.Equals(b.Boxes, "07 / 09", StringComparison.Ordinal)).Basis.Should().Be(1000m);
        report.Breakdown.Single(b => string.Equals(b.Boxes, "14 / 15", StringComparison.Ordinal)).Tax.Should().Be(-21m);
        report.Breakdown.Single(b => string.Equals(b.Boxes, "40 / 41", StringComparison.Ordinal)).Tax.Should().Be(-21m);
        report.Breakdown.Count(b => string.Equals(b.Group, "Excluded movements", StringComparison.Ordinal)).Should().Be(2);
    }

    [HumansFact]
    public void Build_GrossTickets_CountsOnlyBookedVat()
    {
        Post(1, (44100001, 125), (72100001, -125));
        Post(2, (72100001, 25), (47700000, -10), (74700000, -15));
        Post(3, (75900001, 5), (47700000, -5));
        Post(4, (57200001, 125), (44100001, -125));

        var report = Build();

        report.Boxes.Select(b => b.Amount).Should().Equal(15m, 0m, 15m, 0m);
        var split = report.Breakdown.Single();
        split.Boxes.Should().Be("04 / 06");
        split.Basis.Should().BeNull();
        split.Postings.Select(l => l.Entry).Should().Equal(2, 3);
    }

    [HumansFact]
    public void Build_MissingMonthlySplit_FlagsGrossReceipts()
    {
        Post(1, (44100001, 125), (72100001, -125));
        Post(2, (43000000, 121), (70500000, -100), (47700000, -21));

        var report = Build();

        report.Warnings.Should().Contain(w => w.Contains("72100001", StringComparison.Ordinal));
        report.Boxes[0].Amount.Should().Be(21m);
    }

    [HumansFact]
    public void Build_LaterYear_ExplainsMissingSplitChecks()
    {
        var day = new LocalDate(2027, 8, 1);
        Post(1, day, null, (44100001, 125), (72100001, -125));
        Post(2, day, null, (43000000, 121), (70500000, -100), (47700000, -21));

        var report = Build(year: 2027);

        report.Boxes[0].Amount.Should().Be(21m);
        report.Warnings.Should().Contain(w => w.Contains("2027", StringComparison.Ordinal)
            && w.Contains("ticket and bus", StringComparison.OrdinalIgnoreCase));
    }

    [HumansFact]
    public void Build_PairedVat_KeepsBothSidesForReview()
    {
        Post(1, (62600000, 100), (47200000, 21), (41000000, -100), (47700000, -21));
        Post(2, (21500000, 1000), (47200001, 210), (41000000, -1210));
        Post(3, (47700000, 21), (47200000, -231), (47000000, 210));

        var report = Build();

        report.Boxes.Select(b => b.Amount).Should().Equal(21m, 231m, -210m, 0m);
        report.Breakdown.Single(b => string.Equals(b.Boxes, "10/11 or 12/13", StringComparison.Ordinal)).Basis.Should().Be(100m);
        report.Breakdown.Single(b => string.Equals(b.Boxes, "30 / 31", StringComparison.Ordinal)).Basis.Should().Be(1000m);
    }

    [HumansFact]
    public void Build_Withholding_IsolatesCandidates()
    {
        Post(1, (62300000, 100), (47200000, 21), (47510000, -15), (57200001, -106));
        Post(2, (64000000, 500), (47510000, -50), (57200001, -450));
        Post(3, (62100000, 100), (47510000, -19), (57200001, -81));
        Post(4, (47510000, 84), (57200001, -84));
        Post(5, (62300000, 200), (47510000, -30), (41000000, -170));
        Post(6, (62300000, -100), (47510000, 15), (41000000, 85));

        var report = Build();

        report.Boxes.Select(b => b.Amount).Should().Equal(0m, 21m, -21m, null);
        report.Warnings.Should().Contain(w => w.Contains("Box 28", StringComparison.Ordinal));
        report.Breakdown.Single(b => string.Equals(b.Boxes, "02 / 03", StringComparison.Ordinal)).Basis.Should().Be(500m);
        report.Breakdown.Single(b => string.Equals(b.Boxes, "08 / 09", StringComparison.Ordinal)).Basis.Should().Be(100m);
        report.Breakdown.Single(b => string.Equals(b.Boxes, "115?", StringComparison.Ordinal)).Tax.Should().Be(19m);
        report.Breakdown.Single(b => b.Label.StartsWith("Other or accrued", StringComparison.Ordinal)).Tax.Should().Be(30m);
    }

    [HumansTheory]
    [InlineData("Apertura 2026", "Cierre")]
    [InlineData("Asiento de apertura del ejercicio 2026", "Asiento de cierre del ejercicio 2026")]
    public void Build_AnnualBooks_ExcludesBoundaryTransfers(string opening, string closing)
    {
        for (int q = 1; q <= 4; q++)
        {
            Post(q, new LocalDate(2026, 3 * q - 2, 1), null, (43000000, 104 * q), (70500000, -100 * q), (47700000, -4 * q));
        }
        Post(5, new LocalDate(2026, 1, 1), opening, (47200000, 123), (41000000, -123));
        Post(6, new LocalDate(2026, 12, 31), closing, (47700000, 900), (47200000, -300), (12000000, -600));

        var report = Build(annual: true);

        report.Boxes.Select(b => b.Amount).Should().Equal(40m, 0m, 40m, 0m);
        report.Quarters.Select(q => q.Result).Should().Equal(4m, 8m, 12m, 16m);
        report.Breakdown.Single(b => string.Equals(b.Boxes, "01 / 03", StringComparison.Ordinal)).Basis.Should().Be(1000m);
    }

    [HumansFact]
    public void Build_UnmarkedBoundary_WithholdsOnlyAffectedVat()
    {
        Post(1, new LocalDate(2026, 12, 31), null, (47700000, 900), (47200000, -300), (12000000, -600));
        Post(2, (43000000, 121), (70500000, -100), (47700000, -21));

        var report = Build(annual: true);

        report.Quarters[2].Result.Should().Be(21m);
        report.Quarters[3].Output.Should().BeNull();
        report.Quarters[3].Input.Should().BeNull();
        report.Quarters[3].Retained.Should().Be(0m);
        report.Warnings.Should().Contain(w => w.Contains("opening or closing", StringComparison.Ordinal));
    }

    [HumansFact]
    public void Build_YearEndTransactions_PreservesOrdinaryTax()
    {
        var close = new LocalDate(2026, 12, 31);
        Post(1, close, null, (62300000, 100), (47200000, 21), (47510000, -15), (57200001, -106));
        Post(2, close, null, (43000000, 1210), (70500000, -1000), (47700000, -210));
        Post(3, close, null, (47700000, 210), (47200000, -21), (47500000, -189));
        Post(4, new LocalDate(2026, 1, 1), null, (47510000, 15), (57200001, -15));

        var report = Build(annual: true);

        report.Quarters[0].Result.Should().Be(0m);
        report.Quarters[0].Retained.Should().Be(0m);
        report.Quarters[3].Result.Should().Be(189m);
        report.Quarters[3].Retained.Should().Be(15m);
    }

    [HumansTheory]
    [InlineData(2100, 600)]
    [InlineData(2100, 0)]
    [InlineData(0, 600)]
    public void Build_BankAgainstVat_RequiresSettlementReview(int outputDebit, int inputCredit)
    {
        Post(1, (47700000, outputDebit), (47200000, -inputCredit), (57200001, inputCredit - outputDebit));
        _journal.RemoveAll(l => l.Debit == l.Credit);
        Post(2, (64000000, 500), (47510000, -50), (57200001, -450));

        var report = Build();

        report.Boxes.Select(b => b.Amount).Should().Equal(null, null, null, 50m);
        report.Warnings.Should().Contain(w => w.Contains("entry 1", StringComparison.OrdinalIgnoreCase));
        report.Breakdown.Where(b => b.Group.StartsWith("Unresolved VAT", StringComparison.Ordinal))
            .SelectMany(b => b.Postings).Select(p => p.Entry).Should().OnlyContain(n => n == 1);
    }

    [HumansFact]
    public void Build_MixedTaxPayment_WithholdsVat()
    {
        Post(1, (47700000, 2100), (47200000, -600), (47510000, 84), (57200001, -1584));

        var report = Build();

        report.Boxes.Should().OnlyContain(b => b.Amount == null);
        report.Breakdown.Where(b => b.Group.StartsWith("Unresolved VAT", StringComparison.Ordinal))
            .Select(b => b.Tax).Should().BeEquivalentTo([-2100m, -600m]);
    }

    [HumansTheory]
    [InlineData(47700000, 41000001, 2100)]
    [InlineData(47700000, 55500000, 2100)]
    [InlineData(47200000, 55500000, -600)]
    public void Build_VatReductionWithoutBase_RequiresReview(int vat, int other, int debit)
    {
        Post(1, (vat, debit), (other, -debit));

        var report = Build();

        report.Boxes.Select(b => b.Amount).Should().Equal(null, null, null, 0m);
        report.Breakdown.Single().Group.Should().StartWith("Unresolved VAT");
    }

    [HumansFact]
    public void Build_SettlementWithBankFee_RequiresReview()
    {
        Post(1, (47700000, 2100), (62600000, 1), (57200001, -2101));

        var report = Build();

        report.Boxes.Select(b => b.Amount).Should().Equal(null, null, null, 0m);
        report.Warnings.Should().Contain(w => w.Contains("settlement", StringComparison.Ordinal));
    }

    [HumansFact]
    public void Build_AssetCreditNote_ReducesInputVat()
    {
        Post(1, (21500000, -1000), (47200000, -210), (41000000, 1210));

        var report = Build();

        report.Boxes.Select(b => b.Amount).Should().Equal(0m, -210m, 210m, 0m);
    }

    [HumansFact]
    public void Build_UnmarkedOpening_RequiresWithholdingReview()
    {
        Post(1, new LocalDate(2026, 1, 1), null, (12000000, 84), (47510000, -84));

        var report = Build(annual: true);

        report.Quarters[0].Retained.Should().BeNull();
        report.Quarters[0].Result.Should().Be(0m);
        report.Breakdown.Single().Group.Should().StartWith("Unresolved withholding");
    }

    [HumansFact]
    public void Build_MissingQuarter_WithholdsAnnualTotals()
    {
        Post(1, (57200001, 110), (70500000, -100), (47700000, -10));

        var report = Build(annual: true);

        report.Quarters[2].Result.Should().Be(10m);
        report.Boxes.Should().OnlyContain(b => b.Amount == null);
        report.Warnings.Should().Contain(w => w.Contains("Q2", StringComparison.Ordinal));
    }

    [HumansFact]
    public void Build_ConflictingEntries_WithholdsAmounts()
    {
        Post(1, (57200001, 110), (70500000, -100), (47700000, -10));
        _journal[0] = _journal[0] with { EntryId = "a" };
        _journal[1] = _journal[1] with { EntryId = "b" };

        var report = Build();

        report.Boxes.Select(b => b.Amount).Should().Equal(null, null, null, 0m);
        report.Warnings.Should().ContainSingle();
    }

    [HumansFact]
    public void Build_IncompleteEntry_DoesNotAssumeNoTax()
    {
        Post(1, (57200001, 110), (70500000, -100), (47700000, -10));
        _journal.RemoveAt(2);

        var report = Build();

        report.Boxes.Should().OnlyContain(b => b.Amount == null);
        report.Warnings.Should().Contain(w => w.Contains("out of balance", StringComparison.Ordinal));
    }

    [HumansTheory]
    [InlineData(47510000)]
    [InlineData(47200000)]
    public void Build_MissingTaxLeg_WithholdsBothReturns(int missingAccount)
    {
        Post(1, (62300000, 100), (47200000, 21), (47510000, -15), (57200001, -106));
        _journal.RemoveAll(l => l.AccountNum == missingAccount);

        var report = Build();

        report.Boxes.Should().OnlyContain(b => b.Amount == null);
        report.Quarters.Single().Result.Should().BeNull();
        report.Quarters.Single().Retained.Should().BeNull();
        report.Breakdown.Should().ContainSingle();
        report.Warnings.Should().Contain(w => w.Contains("Entry 1 is out of balance", StringComparison.Ordinal));
    }

    [HumansFact]
    public void Build_PaidFees_CountsSignedRetentionOnce()
    {
        Post(1, (62300000, 100), (47200000, 21), (47510000, -15), (57200001, -106));
        Post(2, (64000000, 500), (47510000, -50), (57200001, -450));
        Post(3, (62100000, 100), (47510000, -19), (57200001, -81));
        Post(4, (47510000, 84), (57200001, -84));

        var report = Build();

        report.Boxes.Select(b => b.Amount).Should().Equal(0m, 21m, -21m, 65m);
    }

    [HumansFact]
    public void Build_TaxOnlyPair_FlagsUnclearSettlement()
    {
        Post(1, (47200000, 42), (47700000, -42));

        var report = Build();

        report.Boxes.Select(b => b.Amount).Should().Equal(null, null, null, 0m);
        report.Warnings.Should().Contain(w => w.Contains("settlement", StringComparison.Ordinal));
    }
}
