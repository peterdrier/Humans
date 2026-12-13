using Humans.Finance.Models;
using Humans.Holded.Contracts;
using Humans.Stripe.Contracts;
using NodaTime;

namespace Humans.Finance.Services;

/// <summary>
/// Pure over local mirrors, so a test seeds it directly. Lays each 441 account's Holded ledger beside its linked Stripe
/// account month by month, and finds each Stripe payout's 441 credit and treasury bank line, so the treasurer can see
/// where a red 441 row on /Finance went off. It matches nothing in Holded and writes nothing.
/// </summary>
internal static class StripeLedgerRecon
{
    /// <summary>How far a payout's 441 credit or bank line may sit from Stripe's arrival date (weekends included).</summary>
    internal const int PayoutMatchDays = 4;

    /// <summary>Stripe has not given up on these; failed and cancelled payouts never left.</summary>
    private static bool Counts(StripePayoutInfo p) =>
        p.Status is not ("failed" or "canceled");

    /// <summary><paramref name="feed"/> is the treasury feed around the year (null when unavailable); a bank line
    /// pays one payout across all accounts.</summary>
    internal static List<StripeReconAccountVm> Build(
        int year,
        IReadOnlyList<HoldedChartAccountInfo> accounts,
        IReadOnlyDictionary<int, string> links,
        IReadOnlyDictionary<int, decimal> balances,
        IReadOnlyDictionary<int, IReadOnlyList<HoldedLedgerLineInfo>> ledger,
        IReadOnlyList<StripeAccountBalance> stripeBalances,
        IReadOnlyList<StripeAccountActivity> activity,
        IReadOnlyList<HoldedBankMovementDto>? feed,
        DateTimeZone zone)
    {
        var balanceById = stripeBalances.ToDictionary(b => b.AccountId, StringComparer.Ordinal);
        var activityById = activity.ToDictionary(a => a.AccountId, StringComparer.Ordinal);
        var feedFrom = feed is { Count: > 0 } ? feed.Min(m => m.Date) : (LocalDate?)null;
        var claimedLines = new HashSet<string>(StringComparer.Ordinal);

        return accounts.Select(account =>
        {
            var stripeId = links.GetValueOrDefault(account.Number);
            var balance = stripeId is null ? null : balanceById.GetValueOrDefault(stripeId);
            var stripe = stripeId is null ? null : activityById.GetValueOrDefault(stripeId);
            var lines = ledger.GetValueOrDefault(account.Number) ?? [];
            string? unknown = stripeId is null
                ? "No Stripe account is linked to this ledger account. Link it on the Settings page, Finance tab."
                : balance is null ? $"The Stripe mirror holds no EUR balance for {stripeId}." : null;

            var (opening, months) = Months(year, stripe?.Months ?? [], lines, zone);
            var claimedCredits = new HashSet<HoldedLedgerLineInfo>();
            var payouts = (stripe?.Payouts ?? [])
                .Where(p => Counts(p) && p.ArrivalDate.Year == year)
                .OrderBy(p => p.ArrivalDate).ThenBy(p => p.Id, StringComparer.Ordinal)
                .Select(p => Payout(p, lines, claimedCredits, feed, feedFrom, claimedLines, zone))
                .ToList();

            return new StripeReconAccountVm(
                account.Number, account.Name, stripeId, unknown,
                balances.GetValueOrDefault(account.Number), balance?.TotalEur, stripe?.ReserveHeldEur ?? 0m,
                opening, months, payouts);
        }).ToList();
    }

    /// <summary>Every month either side holds, summed in order; the year's months are returned with the running
    /// difference carried in from before.</summary>
    internal static (decimal Opening, List<StripeReconMonthVm> Months) Months(
        int year, IReadOnlyList<StripeMonthActivity> stripe, IReadOnlyList<HoldedLedgerLineInfo> lines,
        DateTimeZone zone)
    {
        var stripeByMonth = stripe.ToDictionary(m => new YearMonth(m.Year, m.Month));
        var holdedByMonth = lines.GroupBy(l => l.Date.InZone(zone).Date.ToYearMonth())
            .ToDictionary(g => g.Key, g => (Debit: g.Sum(l => l.Debit), Credit: g.Sum(l => l.Credit)));

        var running = 0m;
        var opening = 0m;
        var rows = new List<StripeReconMonthVm>();
        foreach (var month in stripeByMonth.Keys.Concat(holdedByMonth.Keys).Distinct().Order())
        {
            var s = stripeByMonth.GetValueOrDefault(month);
            var (debit, credit) = holdedByMonth.GetValueOrDefault(month);
            var difference = (s?.Net ?? 0m) - (debit - credit);
            running += difference;
            if (month.Year < year) opening = running;
            else if (month.Year == year) rows.Add(new StripeReconMonthVm(month, s, debit, credit, difference, running));
        }
        return (opening, rows);
    }

    private static StripeReconPayoutVm Payout(
        StripePayoutInfo p, IReadOnlyList<HoldedLedgerLineInfo> lines, HashSet<HoldedLedgerLineInfo> claimedCredits,
        IReadOnlyList<HoldedBankMovementDto>? feed, LocalDate? feedFrom, HashSet<string> claimedLines,
        DateTimeZone zone)
    {
        int Gap(LocalDate d) => Math.Abs(Period.Between(p.ArrivalDate, d, PeriodUnits.Days).Days);

        // Nearest first; ties to the earlier entry or line, so a reload pairs the same way.
        var credit = lines
            .Where(l => l.Credit == p.AmountEur && l.Debit == 0m && !claimedCredits.Contains(l)
                        && Gap(l.Date.InZone(zone).Date) <= PayoutMatchDays)
            .OrderBy(l => Gap(l.Date.InZone(zone).Date)).ThenBy(l => l.EntryNumber).ThenBy(l => l.Line)
            .FirstOrDefault();
        if (credit is not null) claimedCredits.Add(credit);

        var line = feed?
            .Where(m => m.Amount == p.AmountEur && !claimedLines.Contains(m.Id) && Gap(m.Date) <= PayoutMatchDays)
            .OrderBy(m => Gap(m.Date)).ThenBy(m => m.Id, StringComparer.Ordinal)
            .FirstOrDefault();
        if (line is not null) claimedLines.Add(line.Id);

        var state = line is not null ? StripePayoutBankState.Matched
            : feed is null ? StripePayoutBankState.NoFeed
            // An empty synced window proves no coverage boundary: the lines may simply be missing.
            : p.ArrivalDate.PlusDays(PayoutMatchDays) < feedFrom ? StripePayoutBankState.BeforeFeed
            : StripePayoutBankState.NotOnFeed;

        return new StripeReconPayoutVm(
            p.Id, p.AmountEur, p.Status, p.ArrivalDate,
            credit?.EntryNumber, credit?.Date.InZone(zone).Date,
            line?.Id, line?.Date, line?.Status, state);
    }
}
