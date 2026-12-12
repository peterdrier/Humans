using AwesomeAssertions;
using Humans.Finance.Models;
using Humans.Finance.Services;
using Humans.Holded.Contracts;
using Humans.Stripe.Contracts;
using NodaTime;

namespace Humans.Finance.Tests;

public class StripeLedgerReconTests
{
    private static readonly DateTimeZone Madrid = FixedOrgTimeZone.Madrid.Zone;
    private static readonly Instant Synced = Instant.FromUtc(2026, 12, 1, 0, 0);
    private const int Store = 44100003;
    private const int Tickets = 44100004;

    private static HoldedLedgerLineInfo Ledger(int entry, LocalDate date, decimal debit, decimal credit) =>
        new(entry, 1, Store, date.AtStartOfDayInZone(Madrid).ToInstant().Plus(Duration.FromHours(12)), null, null,
            debit, credit);

    private static StripeMonthActivity Month(int year, int month, decimal charges = 0m, decimal fees = 0m,
        decimal payouts = 0m, decimal reserves = 0m) =>
        new(year, month, charges, fees, 0m, reserves, payouts, 0m);

    private static StripePayoutInfo Payout(string id, decimal amount, LocalDate arrival, string status = "paid") =>
        new(id, amount, status, true, arrival);

    private static HoldedBankMovementDto Bank(string id, LocalDate date, decimal amount) =>
        new() { Id = id, Date = date, Amount = amount, Status = "pending" };

    private static List<StripeReconAccountVm> Build(
        IReadOnlyList<HoldedLedgerLineInfo> lines,
        StripeAccountActivity? activity,
        decimal stripeBalance,
        IReadOnlyList<HoldedBankMovementDto>? feed = null,
        IReadOnlyDictionary<int, string>? links = null)
    {
        links ??= new Dictionary<int, string> { [Store] = "acct_s" };
        return StripeLedgerRecon.Build(
            2026,
            [new HoldedChartAccountInfo(Store, "Stripe Store", null, false, 0m)],
            links,
            new Dictionary<int, decimal> { [Store] = lines.Sum(l => l.Debit - l.Credit) },
            new Dictionary<int, IReadOnlyList<HoldedLedgerLineInfo>> { [Store] = lines },
            [new StripeAccountBalance("acct_s", stripeBalance, 0m, Synced)],
            activity is null ? [] : [activity],
            feed ?? [],
            Madrid);
    }

    [HumansFact]
    public void Build_BookedLikeStripe_NoDifference()
    {
        var activity = new StripeAccountActivity("acct_s", 0m,
            [Month(2026, 3, charges: 1000m, fees: 30m), Month(2026, 4, payouts: -970m)],
            [Payout("po_1", 970m, new LocalDate(2026, 4, 2))]);
        var lines = new[]
        {
            Ledger(1, new LocalDate(2026, 3, 10), 1000m, 0m),
            Ledger(2, new LocalDate(2026, 3, 31), 0m, 30m),
            Ledger(3, new LocalDate(2026, 4, 3), 0m, 970m),
        };

        var account = Build(lines, activity, 0m, [Bank("b1", new LocalDate(2026, 4, 3), 970m)]).Single();

        account.Difference.Should().Be(0m);
        account.Months.Should().OnlyContain(m => m.Difference == 0m && m.RunningDifference == 0m);
        account.Payouts.Single().Should().Match<StripeReconPayoutVm>(p =>
            p.LedgerEntryNumber == 3 && string.Equals(p.BankMovementId, "b1", StringComparison.Ordinal) && p.BankState == StripePayoutBankState.Matched);
    }

    [HumansFact]
    public void Build_PayoutNeverBooked_RunningDifferenceFromItsMonth()
    {
        var activity = new StripeAccountActivity("acct_s", 0m,
            [Month(2026, 3, charges: 1000m), Month(2026, 4, payouts: -1000m), Month(2026, 5, charges: 50m)],
            [Payout("po_1", 1000m, new LocalDate(2026, 4, 2))]);
        var lines = new[]
        {
            Ledger(1, new LocalDate(2026, 3, 10), 1000m, 0m),
            Ledger(4, new LocalDate(2026, 5, 10), 50m, 0m),
        };

        var account = Build(lines, activity, 50m, [Bank("b1", new LocalDate(2026, 4, 2), 1000m)]).Single();

        account.Difference.Should().Be(-1000m, "Holded still holds the 1,000 Stripe paid out");
        account.Months.Select(m => (m.Month.Month, m.Difference, m.RunningDifference)).Should().Equal(
            (3, 0m, 0m), (4, -1000m, -1000m), (5, 0m, -1000m));
        account.Payouts.Single().Should().Match<StripeReconPayoutVm>(p =>
            p.LedgerEntryNumber == null && p.BankState == StripePayoutBankState.Matched);
    }

    [HumansFact]
    public void Build_ReserveHeld_ExplainsTheDifference()
    {
        var activity = new StripeAccountActivity("acct_s", 300m,
            [Month(2026, 6, charges: 1000m, reserves: -300m)], []);

        var account = Build([Ledger(1, new LocalDate(2026, 6, 1), 1000m, 0m)], activity, 700m).Single();

        account.Difference.Should().Be(-300m);
        account.Unexplained.Should().Be(0m);
    }

    [HumansFact]
    public void Build_EarlierYears_CarriedAsOpening()
    {
        var activity = new StripeAccountActivity("acct_s", 0m,
            [Month(2025, 11, charges: 200m), Month(2026, 1, charges: 10m)], []);
        var lines = new[]
        {
            Ledger(1, new LocalDate(2025, 11, 5), 150m, 0m),
            Ledger(2, new LocalDate(2026, 1, 5), 10m, 0m),
        };

        var account = Build(lines, activity, 210m).Single();

        account.OpeningDifference.Should().Be(50m);
        account.Months.Should().ContainSingle().Which.RunningDifference.Should().Be(50m);
    }

    [HumansFact]
    public void Build_Payouts_FeedStateWithoutFailures()
    {
        var feed = new[] { Bank("b-old", new LocalDate(2026, 3, 1), 5m) };
        var activity = new StripeAccountActivity("acct_s", 0m, [], [
            Payout("po_before", 10m, new LocalDate(2026, 1, 10)),
            Payout("po_missing", 20m, new LocalDate(2026, 6, 10)),
            Payout("po_failed", 30m, new LocalDate(2026, 6, 10), "failed"),
            Payout("po_other_year", 40m, new LocalDate(2025, 6, 10)),
        ]);

        var payouts = Build([], activity, 0m, feed).Single().Payouts.ToDictionary(p => p.PayoutId, p => p.BankState, StringComparer.Ordinal);
        var noFeed = StripeLedgerRecon.Build(2026,
            [new HoldedChartAccountInfo(Store, "Stripe Store", null, false, 0m)],
            new Dictionary<int, string> { [Store] = "acct_s" }, new Dictionary<int, decimal>(),
            new Dictionary<int, IReadOnlyList<HoldedLedgerLineInfo>>(), [], [activity], null, Madrid);

        payouts.Should().BeEquivalentTo(new Dictionary<string, StripePayoutBankState>(StringComparer.Ordinal)
        {
            ["po_before"] = StripePayoutBankState.BeforeFeed,
            ["po_missing"] = StripePayoutBankState.NotOnFeed,
        });
        noFeed.Single().Payouts.Should().OnlyContain(p => p.BankState == StripePayoutBankState.NoFeed);
    }

    [HumansFact]
    public void Build_EmptySyncedFeed_PayoutNotOnFeed()
    {
        var activity = new StripeAccountActivity("acct_s", 0m, [], [Payout("po_1", 10m, new LocalDate(2026, 1, 10))]);

        var payout = Build([], activity, 0m, []).Single().Payouts.Single();

        payout.BankState.Should().Be(StripePayoutBankState.NotOnFeed);
    }

    [HumansFact]
    public void Build_TwinPayouts_BankLineClaimedOnce()
    {
        var day = new LocalDate(2026, 7, 1);
        var accounts = new List<HoldedChartAccountInfo>
        {
            new(Store, "Stripe Store", null, false, 0m),
            new(Tickets, "Stripe Tickets", null, false, 0m),
        };

        var result = StripeLedgerRecon.Build(2026, accounts,
            new Dictionary<int, string> { [Store] = "acct_s", [Tickets] = "acct_t" },
            new Dictionary<int, decimal>(), new Dictionary<int, IReadOnlyList<HoldedLedgerLineInfo>>(),
            [],
            [
                new StripeAccountActivity("acct_s", 0m, [], [Payout("po_s", 100m, day)]),
                new StripeAccountActivity("acct_t", 0m, [], [Payout("po_t", 100m, day)]),
            ],
            [Bank("b1", day, 100m), Bank("b0", day.PlusDays(-30), 1m)], Madrid);

        result.SelectMany(a => a.Payouts).Select(p => p.BankState)
            .Should().BeEquivalentTo([StripePayoutBankState.Matched, StripePayoutBankState.NotOnFeed]);
    }

    [HumansFact]
    public void Build_Unlinked_SaysWhyKeepingHoldedSide()
    {
        var account = Build([Ledger(1, new LocalDate(2026, 2, 1), 75m, 0m)], null, 0m,
            links: new Dictionary<int, string>()).Single();

        account.StripeAccountId.Should().BeNull();
        account.StripeBalance.Should().BeNull();
        account.Unknown.Should().Contain("Settings");
        account.Months.Single().HoldedNet.Should().Be(75m);
    }
}
