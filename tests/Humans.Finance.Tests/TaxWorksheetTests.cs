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
    private void Post(int entry, params (int Account, decimal Debit)[] legs)
    {
        legs.Sum(l => l.Debit).Should().Be(0);
        _journal.AddRange(legs.Select((leg, index) => new HoldedLedgerLineInfo(entry, index + 1,
            leg.Account, Day.AtStartOfDayInZone(Madrid).ToInstant(), null, null,
            Math.Max(0, leg.Debit), Math.Max(0, -leg.Debit))));
    }

    private TaxFormsVm Build(bool annual = false)
    {
        var from = new LocalDate(2026, annual ? 1 : 7, 1);
        var to = new LocalDate(2026, annual ? 12 : 9, annual ? 31 : 30);
        return TaxWorksheet.Build(new(2026, annual ? 0 : 3, 2026, from, to, to, null, null, [], [], [], []),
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

    [HumansFact]
    public void Build_AnnualBooks_ExcludesBoundaryTransfers()
    {
        for (int q = 1; q <= 4; q++)
        {
            var day = new LocalDate(2026, 3 * q - 2, 1).AtStartOfDayInZone(Madrid).ToInstant();
            _journal.Add(new(q, 1, 43000000, day, null, null, 104 * q, 0));
            _journal.Add(new(q, 2, 70500000, day, null, null, 0, 100 * q));
            _journal.Add(new(q, 3, 47700000, day, null, null, 0, 4 * q));
        }
        foreach (var (number, date, marker) in new[] { (5, new LocalDate(2026, 1, 1), "Apertura 2026"),
                     (6, new LocalDate(2026, 12, 31), "Cierre") })
        {
            var when = date.AtStartOfDayInZone(Madrid).ToInstant();
            _journal.Add(new(number, 1, 47200000, when, null, marker, 123, 0));
            _journal.Add(new(number, 2, 41000000, when, null, marker, 0, 123));
        }

        var report = Build(annual: true);

        report.Boxes.Select(b => b.Amount).Should().Equal(40m, 0m, 40m, 0m);
        report.Quarters.Select(q => q.Result).Should().Equal(4m, 8m, 12m, 16m);
        report.Breakdown.Single(b => string.Equals(b.Boxes, "01 / 03", StringComparison.Ordinal)).Basis.Should().Be(1000m);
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
