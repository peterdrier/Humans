using Humans.Finance.Models;
using Humans.Holded.Contracts;
using NodaTime;

namespace Humans.Finance.Services;

/// <summary>Stock includes result transfers. Activity excludes both sides of those transfers.
/// Each opening replaces the previous book after reconciliation, never adds to it.</summary>
internal static class StatementLedger
{
    internal static StatementPeriod Build(
        IReadOnlyList<HoldedLedgerLineInfo> lines, IReadOnlyDictionary<int, HoldedChartAccountInfo> chart,
        DateTimeZone zone, LocalDate from, LocalDate to, StatementMode mode, StatementReport report)
    {
        var issues = new List<StatementIssue>();
        var opening = new Dictionary<int, decimal>();
        var closing = new Dictionary<int, decimal>();
        var movement = new Dictionary<int, decimal>();
        var adjustments = new List<StatementSource>();
        var flows = new List<(CashActivity Activity, StatementSource Source)>();
        var assetSuppliers = new Dictionary<int, (int Purchase, bool OnlyAssets)>();
        var entries = lines.Where(l => l.Date.InZone(zone).Date <= to)
            .GroupBy(l => (Day: l.Date.InZone(zone).Date, l.EntryNumber))
            .Select(g =>
            {
                var entry = g.ToList();
                var net = entry.Sum(l => l.Credit - l.Debit);
                return (g.Key.Day, g.Key.EntryNumber, Entry: entry, Net: net, Kind: Identify(entry, g.Key.Day, net));
            })
            .GroupBy(g => g.Day).OrderBy(day => day.Key)
            // Order each day before applying it so a January sale cannot obscure an exact reopening.
            .SelectMany(day => day.OrderBy(g => g.Kind != EntryKind.Opening)
                .ThenByDescending(g => g.Day.DayOfYear == 1 && CanReset(g.Kind, g.Net, g.Entry)
                    && CheckBoundary(closing, g.Entry, false, null))
                .ThenBy(g => g.EntryNumber));
        var hasOpening = false;
        var hasHistory = false;
        var boundary = false;
        int? lastYear = null;
        foreach (var (day, number, entry, net, identified) in entries)
        {
            if (net != 0m)
                issues.Add(new("Entry does not balance. Check for missing legs.", Entry: number, Difference: net));
            if (entry.Select(l => l.EntryId).OfType<string>().Distinct(StringComparer.Ordinal).Skip(1).Any())
                issues.Add(new("Different Holded entries share this journal number. Verify the source lines.", Entry: number));

            var kind = IdentifyBoundary(identified, entry, day, closing, lastYear, issues);
            if (lastYear != day.Year)
            {
                if (lastYear != null && kind != EntryKind.Opening)
                    issues.Add(new($"No opening identified for {day.Year}. Balances carry forward from {lastYear.Value}.", Entry: number));
                lastYear = day.Year;
                boundary = false;
            }
            if (kind == EntryKind.Closing)
            {
                CheckBoundary(closing, entry, closingEntry: true, issues);
                boundary = true;
                continue;
            }
            if (kind == EntryKind.Opening)
            {
                if (closing.Count != 0) CheckBoundary(closing, entry, closingEntry: false, issues);
                ResetBook(entry, closing, assetSuppliers);
                if (day <= from)
                {
                    opening.Clear();
                    hasOpening = true;
                }
            }
            else if (boundary)
            {
                issues.Add(new("Posting follows a closing entry. Check the year-end sequence.", Entry: number));
                boundary = false;
            }

            var before = day < from || (day == from && kind == EntryKind.Opening);
            hasHistory |= before;
            var active = !before && kind == EntryKind.Ordinary;
            var cash = active ? StatementCash.Classify(entry) : [];
            var supplierInvestment = report == StatementReport.Cash && kind == EntryKind.Ordinary
                && TrackAssetSuppliers(entry, closing, assetSuppliers, active ? issues : null);
            if (supplierInvestment && cash is [{ Activity: CashActivity.Operating, Amount: var payment }])
                cash = [(CashActivity.Investing, payment)];
            var investment = cash.Count == 1 && cash[0].Activity == CashActivity.Investing;
            var operating = cash.Any(f => f.Activity == CashActivity.Operating);
            foreach (var line in entry)
            {
                var account = line.AccountNum;
                var amount = line.Credit - line.Debit;
                closing[account] = closing.GetValueOrDefault(account) + amount;
                if (before) opening[account] = opening.GetValueOrDefault(account) + amount;
                // Investment payables and VAT included in investing cash stay out of operating working capital.
                if (supplierInvestment || report == StatementReport.Cash && investment && account / 100000 is 472 or 477) continue;
                if (active) movement[account] = movement.GetValueOrDefault(account) + amount;
                if (active && report == StatementReport.Cash && mode == StatementMode.Spain && IsResult(account)
                    && AdjustsResult(account, operating, entry))
                    adjustments.Add(new(account, chart.GetValueOrDefault(account)?.Name, -amount, number));
            }
            AppendCashFlows(cash, entry, chart, flows, issues);
        }

        if (lastYear < to.Year)
            issues.Add(new($"No postings through this date in {to.Year}. Balances carry forward from {lastYear.Value}. Verify the opening in Holded."));
        if (!hasOpening)
            issues.Add(new("No opening entry identified before activity. Positions show accumulated postings only. Verify initial balances in Holded."));
        if (closing.Count == 0)
            issues.Add(new("No postings through this date. Closing balances are unknown."));
        CheckBalances(closing, movement, issues);

        List<StatementSource> Sources(Dictionary<int, decimal> amounts) =>
            [.. amounts.Select(a => new StatementSource(a.Key, chart.GetValueOrDefault(a.Key)?.Name, a.Value))];

        var rows = StatementRows.Build(mode, report, Sources(opening), Sources(closing), Sources(movement), flows, adjustments, hasHistory, issues);
        var products = report == StatementReport.Income && from.Year == 2026 && to.Year == 2026
            ? Products(movement, chart, issues) : [];
        return new(from, to, rows, issues, products);
    }

    private static EntryKind IdentifyBoundary(
        EntryKind kind, List<HoldedLedgerLineInfo> entry, LocalDate day,
        Dictionary<int, decimal> closing, int? lastYear, List<StatementIssue> issues)
    {
        var net = entry.Sum(l => l.Credit - l.Debit);
        var number = entry[0].EntryNumber;
        if (CanReset(kind, net, entry) && closing.Values.Any(v => v != 0m))
        {
            if (day.Month == 12 && day.Day == 31 && CheckBoundary(closing, entry, true, null))
            {
                kind = EntryKind.Closing;
                issues.Add(new("Unlabelled entry clears every balance. Treated as year-end closing. Verify in Holded.", Entry: number));
            }
            else if (day.DayOfYear == 1 && lastYear < day.Year && CheckBoundary(closing, entry, false, null))
            {
                kind = EntryKind.Opening;
                issues.Add(new("Unlabelled entry repeats the previous book. Treated as opening. Verify in Holded.", Entry: number));
            }
        }
        return kind;
    }

    private static void ResetBook(
        IReadOnlyList<HoldedLedgerLineInfo> entry, Dictionary<int, decimal> closing,
        Dictionary<int, (int Purchase, bool OnlyAssets)> assetSuppliers)
    {
        foreach (var account in assetSuppliers.Keys.ToList())
        {
            var carried = entry.Where(l => l.AccountNum == account).Sum(l => l.Credit - l.Debit);
            if (carried <= 0m) assetSuppliers.Remove(account);
            else if (carried != closing.GetValueOrDefault(account))
                assetSuppliers[account] = (assetSuppliers[account].Purchase, false);
        }
        closing.Clear();
    }

    private static void AppendCashFlows(
        IReadOnlyList<(CashActivity Activity, decimal Amount)> cash, IReadOnlyList<HoldedLedgerLineInfo> entry,
        IReadOnlyDictionary<int, HoldedChartAccountInfo> chart,
        List<(CashActivity Activity, StatementSource Source)> flows, List<StatementIssue> issues)
    {
        if (cash.Count == 0) return;
        var number = entry[0].EntryNumber;
        var banks = entry.Where(l => StatementCash.IsCash(l.AccountNum)).Select(l => l.AccountNum).Distinct().ToList();
        var bank = banks.Count == 1 ? banks[0] : 0;
        foreach (var (activity, amount) in cash)
        {
            // A split payment is traceable to the whole entry, not to an arbitrary bank leg.
            flows.Add((activity, new StatementSource(bank, chart.GetValueOrDefault(bank)?.Name, amount, number)));
            if (activity == CashActivity.Unclassified)
                issues.Add(new("Cash movement needs classification. It is included only in the cash change.", Entry: number, Difference: amount));
        }
    }

    private static void CheckBalances(
        Dictionary<int, decimal> closing, Dictionary<int, decimal> movement, List<StatementIssue> issues)
    {
        foreach (var (account, amount) in closing)
        {
            if (Position(account, amount) == BalanceLine.Unknown)
                issues.Add(new("Unmapped account. Excluded from classified balances. Check the difference.", account, Difference: amount));
            if (account / 100000 == 555 && amount != 0m)
                issues.Add(new("Suspense balance included in short-term debt. Confirm the counterparty.", account, Difference: amount));
            if (account / 100000 is 400 or 410 && amount < 0m || account / 100000 is 430 or 440 or 441 && amount > 0m)
                issues.Add(new("Opposite balance. Review advances, refunds and settlement before netting.", account, Difference: amount));
        }
        foreach (var (account, amount) in movement)
        {
            if (IsResult(account) && Result(account) == IncomeLine.Other)
                issues.Add(new("Unmapped result account. Included in the surplus pending classification.", account, Difference: amount));
        }
    }

    // Historical posting conventions, not today's Store catalog. Two different container revenues
    // share a single cost account. The power pool includes both generators and department spend.
    private static List<ProductResult> Products(Dictionary<int, decimal> movement,
        IReadOnlyDictionary<int, HoldedChartAccountInfo> chart, List<StatementIssue> issues)
    {
        var results = new List<ProductResult>();
        var matched = new HashSet<int>();
        void Match(string product, int[] income, int? recharge, params int[] costs)
        {
            int[] recharges = recharge is { } number ? [number] : [];
            var accounts = income.Concat(recharges).Concat(costs).ToList();
            if (!accounts.Any(movement.ContainsKey)) return;
            matched.UnionWith(accounts);
            decimal? Amount(int[] numbers) => numbers.Length == 0 || numbers.Any(n => !chart.ContainsKey(n))
                ? null : numbers.Sum(n => movement.GetValueOrDefault(n));
            var sales = Amount(income);
            var transfer = Amount(recharges);
            var cost = costs.All(movement.ContainsKey) ? -Amount(costs) : null;
            var margin = sales + (recharge.HasValue ? transfer : 0m) - cost;
            foreach (var missing in accounts.Where(n => !chart.ContainsKey(n) && !movement.ContainsKey(n)))
                issues.Add(new($"{product} account {missing} is missing from the chart. Its breakdown is incomplete."));
            results.Add(new(product, sales, transfer, cost, margin, [.. accounts.Where(movement.ContainsKey).Select(n => new StatementSource(n, chart.GetValueOrDefault(n)?.Name, movement[n]))]));
        }

        Match("Tickets", [72100001], null);
        Match("Buses", [75900001], null, 62900130);
        Match("Ice", [75900002], 62990009, 62900134);
        Match("Water", [75900003], 62990010);
        Match("Containers", [75900004, 75900005], 62990008, 62900133);
        Match("Power", [75900006], 62990001, 62900124, 62900117);
        Match("Cabins", [75900007], 62990007, 62900132);
        Match("Gas", [75900008], 62990006, 62900131);
        Match("Fire extinguishers", [75900009], 62990004, 62900123);
        Match("Pallets", [75900010], 62990011, 62900142);
        Match("Skips", [75900011], 62990003);
        Match("Augers", [75900012], 62990005);
        Match("Earth rods", [75900013], 62990002);
        Match("Water cubes", [75900014], 62990012, 62900143);
        Match("Storage", [75900015], null);
        Match("Package delivery", [75900016], 62990013, 62900144);
        foreach (var n in movement.Keys.Where(n => n / 100000 == 759 || n / 10000 == 6299).Except(matched))
            issues.Add(new("No product match. This posting remains in the P&L.", n, Difference: movement[n]));
        return results;
    }

    private enum EntryKind { Ordinary, Opening, Closing, Transfer }

    private static bool CanReset(EntryKind kind, decimal net, List<HoldedLedgerLineInfo> entry) =>
        kind == EntryKind.Ordinary && net == 0m && entry.Any(l => l.AccountNum is >= 10000000 and < 14000000)
        && entry.All(l => l.AccountNum < 60000000);

    // The mirror has no invoice-to-payment key. Equal amounts alone cannot identify an asset payment.
    private static bool TrackAssetSuppliers(List<HoldedLedgerLineInfo> entry, Dictionary<int, decimal> book,
        Dictionary<int, (int Purchase, bool OnlyAssets)> suppliers, List<StatementIssue>? issues)
    {
        var purchase = entry.Any(l => l.AccountNum / 1000000 is >= 20 and <= 23 && l.Debit > l.Credit);
        if (!purchase && suppliers.Count == 0) return false;
        var balanced = entry.Sum(l => l.Credit - l.Debit) == 0m;
        var payables = entry.Where(l => l.AccountNum / 1000000 is 40 or 41 && l.Credit != l.Debit
            && Position(l.AccountNum, l.Credit - l.Debit) == BalanceLine.Payables);
        foreach (var group in payables.GroupBy(l => l.AccountNum))
        {
            var account = group.Key;
            var change = group.Sum(l => l.Credit - l.Debit);
            var prior = book.GetValueOrDefault(account);
            var known = suppliers.TryGetValue(account, out var invoice);
            if (purchase && change > 0m)
            {
                var assetOnly = balanced && entry.All(l => l.AccountNum == account
                    ? l.Debit == 0m : l.Credit == 0m && l.AccountNum / 100000 is >= 200 and <= 239 or 472);
                invoice = (entry[0].EntryNumber, assetOnly && (prior == 0m || invoice.OnlyAssets));
                if (assetOnly)
                {
                    if (prior + change > 0m) suppliers[account] = invoice;
                    return true;
                }
            }
            else if (!known) continue;

            var paid = change < 0m && entry.Any(l => StatementCash.IsCash(l.AccountNum) && l.Credit > l.Debit);
            var settlement = paid && balanced && invoice.OnlyAssets && prior + change >= 0m
                && entry.All(l => l.AccountNum == account
                    ? l.Credit == 0m : StatementCash.IsCash(l.AccountNum) && l.Debit == 0m);
            if (prior + change <= 0m) suppliers.Remove(account);
            else suppliers[account] = (invoice.Purchase, settlement);
            if (settlement) return true;
            if (paid || purchase)
                issues?.Add(new("Fixed asset booked to a trade supplier. Check which payments belong in investing instead of operating cash.",
                    account, invoice.Purchase));
        }
        return false;
    }

    // Trade accruals already offset the result through the change in working capital.
    private static bool AdjustsResult(int account, bool operating, List<HoldedLedgerLineInfo> entry) =>
        Result(account) switch
        {
            IncomeLine.Exchange => !operating && !entry.Any(l => l.AccountNum / 1000000 is >= 40 and <= 44),
            IncomeLine.FinanceIncome or IncomeLine.FinanceCost => (!operating || account / 100000 is not (669 or 769))
                && (entry.Any(l => StatementCash.IsCash(l.AccountNum) && l.Debit != l.Credit)
                    || !entry.Any(l => l.AccountNum / 1000000 is >= 40 and <= 44 && l.Debit != l.Credit)),
            IncomeLine.Grants => entry.Any(l => l.AccountNum / 100000 == 842),
            IncomeLine.Depreciation or IncomeLine.Disposals or IncomeLine.Releases or IncomeLine.Provisions
                or IncomeLine.Instruments or IncomeLine.FairValue => true,
            _ => false,
        };

    private static EntryKind Identify(IReadOnlyList<HoldedLedgerLineInfo> entry, LocalDate day, decimal net)
    {
        var accounts = entry.Select(l => l.AccountNum / 100000).ToArray();
        var yearEnd = day is { Month: 12, Day: 31 };
        // A labelled close can be incomplete in the mirror. It still cannot represent cash activity.
        if (yearEnd && accounts.All(a => a < 600) && Marks().Overlaps(["closing", "closing entry",
            "cierre", "cierre ejercicio", "cierre del ejercicio", "asiento de cierre",
            "asiento de cierre ejercicio", "asiento de cierre del ejercicio"]))
            return EntryKind.Closing;
        if (net != 0m) return EntryKind.Ordinary;
        if (accounts.Contains(129) && accounts.Any(a => a is >= 600 and < 800)
            && accounts.All(a => a is 129 or >= 600 and < 800))
            return EntryKind.Transfer;
        if (accounts.Any(a => a is >= 130 and <= 139) && accounts.Any(IsDirect)
            && accounts.All(a => a is >= 130 and <= 139 || IsDirect(a)))
            return EntryKind.Transfer;

        if (yearEnd && accounts.All(a => a is >= 600 and < 800)
            && Marks().Overlaps(["regularization", "regularización", "regularizacion", "asiento de regularización", "closing"]))
            return EntryKind.Transfer;
        if (day.DayOfYear == 1 && accounts.All(a => a < 600) && Marks().Overlaps(["opening", "opening entry", "opening balance",
            "apertura", "apertura ejercicio", "apertura del ejercicio", "asiento de apertura",
            "asiento de apertura ejercicio", "asiento de apertura del ejercicio"]))
            return EntryKind.Opening;
        return EntryKind.Ordinary;

        HashSet<string> Marks() => entry.SelectMany(l => new[] { l.Type, l.Description })
            .OfType<string>().Select(t => t.Trim().ToLowerInvariant())
            .Select(t => t.EndsWith($" {day.Year}", StringComparison.Ordinal) ? t[..^5] : t).ToHashSet(StringComparer.Ordinal);
    }

    private static bool CheckBoundary(
        Dictionary<int, decimal> book, IReadOnlyList<HoldedLedgerLineInfo> entry, bool closingEntry, List<StatementIssue>? issues)
    {
        var matches = true;
        var boundary = entry.GroupBy(l => l.AccountNum).ToDictionary(g => g.Key, g => g.Sum(l => l.Credit - l.Debit));
        foreach (var account in book.Keys.Union(boundary.Keys))
        {
            var difference = book.GetValueOrDefault(account) - (closingEntry ? -1 : 1) * boundary.GetValueOrDefault(account);
            if (difference != 0m)
            {
                matches = false;
                issues?.Add(new(closingEntry
                    ? "Closing entry does not clear the book. The figures exclude this closing. Check the pre-close balance."
                    : "Opening differs from the prior close. The new opening replaces it.",
                    account, entry[0].EntryNumber, difference));
            }
        }
        return matches;
    }

    internal static bool IsResult(int number) => number is >= 60000000 and < 80000000;

    internal static BalanceLine Position(int number, decimal creditLessDebit)
    {
        if (StatementCash.IsCash(number)) return BalanceLine.Cash;
        return (number / 100000) switch
        {
            >= 200 and <= 209 or 280 or 290 => BalanceLine.Intangible,
            >= 210 and <= 219 or >= 230 and <= 239 or 281 or 291 => BalanceLine.Tangible,
            >= 220 and <= 229 or 282 or 292 => BalanceLine.Property,
            >= 240 and <= 279 or 283 or >= 293 and <= 299 => BalanceLine.LongInvestment,
            474 => BalanceLine.DeferredTaxAsset,
            >= 300 and <= 399 or 407 => BalanceLine.Stock,
            447 or 448 or 495 => BalanceLine.Users,
            >= 430 and <= 437 or 440 or 441 or 446 or 449 or 460 or 464 or 490 or 493 or 544 or 558 => BalanceLine.Debtors,
            >= 470 and <= 473 => BalanceLine.TaxAsset,
            480 or 567 => BalanceLine.Prepayments,
            551 or 552 or 559 when creditLessDebit > 0m => BalanceLine.ShortDebt,
            >= 530 and <= 549 or 551 or 552 or 559 or 565 or 566 or >= 593 and <= 598 => BalanceLine.ShortInvestment,
            >= 580 and <= 584 or 599 => BalanceLine.HeldForSale,
            >= 100 and <= 104 => BalanceLine.Fund,
            >= 110 and <= 115 => BalanceLine.Reserves,
            118 or 119 => BalanceLine.Contributions,
            120 or 121 => BalanceLine.Retained,
            129 or >= 600 and < 800 => BalanceLine.Result,
            >= 130 and <= 132 or >= 840 and <= 842 or >= 940 and <= 942 => BalanceLine.Grants,
            133 or 134 or 137 => BalanceLine.Adjustments,
            var prefix when IsDirect(prefix) => BalanceLine.Adjustments,
            >= 140 and <= 149 => BalanceLine.LongProvisions,
            >= 150 and <= 180 or 185 or 189 => BalanceLine.LongDebt,
            479 => BalanceLine.DeferredTaxLiability,
            181 => BalanceLine.LongDeferrals,
            499 or 529 => BalanceLine.ShortProvisions,
            >= 500 and <= 528 or 555 or 556 or 560 or 561 or 569 or >= 585 and <= 589 => BalanceLine.ShortDebt,
            412 => BalanceLine.Beneficiaries,
            >= 400 and <= 406 or 410 or 411 or 419 or 438 or 465 or 466 => BalanceLine.Payables,
            475 or 476 or 477 => BalanceLine.TaxLiability,
            485 or 568 => BalanceLine.Deferrals,
            _ => BalanceLine.Unknown,
        };
    }

    private static bool IsDirect(int prefix) => prefix is 800 or 802 or 810 or 812 or 830 or >= 833 and <= 838
        or >= 840 and <= 842 or >= 850 and <= 859 or >= 890 and <= 899
        or 900 or 902 or 910 or 912 or >= 940 and <= 942 or >= 950 and <= 959 or >= 991 and <= 994;

    internal static IncomeLine Result(int number) => (number / 100000) switch
    {
        720 => IncomeLine.Dues,
        721 => IncomeLine.Users,
        722 or 723 => IncomeLine.Sponsors,
        728 or 740 or 747 or 748 => IncomeLine.Grants,
        >= 700 and <= 709 => IncomeLine.Sales,
        650 or 651 or 653 or 654 or 658 => IncomeLine.Aid,
        >= 710 and <= 719 => IncomeLine.Stock,
        >= 730 and <= 739 => IncomeLine.OwnWork,
        >= 600 and <= 612 or 693 or 793 => IncomeLine.Purchases,
        >= 750 and <= 759 => IncomeLine.OtherIncome,
        >= 640 and <= 649 => IncomeLine.Staff,
        >= 620 and <= 629 => IncomeLine.Services,
        631 or 634 or 636 or 639 or 655 or 656 or 659 or 694 or 695 or 794 => IncomeLine.OtherCosts,
        >= 680 and <= 689 => IncomeLine.Depreciation,
        745 or 746 => IncomeLine.Releases,
        795 => IncomeLine.Provisions,
        >= 670 and <= 672 or >= 770 and <= 772 or >= 690 and <= 692 or >= 790 and <= 792 => IncomeLine.Disposals,
        760 or 761 or 762 or 767 or 769 => IncomeLine.FinanceIncome,
        660 or 661 or 662 or 664 or 665 or 669 => IncomeLine.FinanceCost,
        663 or 763 => IncomeLine.FairValue,
        668 or 768 => IncomeLine.Exchange,
        666 or 667 or 673 or 675 or 766 or 773 or 775 or >= 696 and <= 699 or >= 796 and <= 799 => IncomeLine.Instruments,
        630 or 633 or 638 => IncomeLine.Tax,
        _ => IncomeLine.Other,
    };
}

internal enum BalanceLine
{
    Unknown, Intangible, Tangible, Property, LongInvestment, DeferredTaxAsset,
    HeldForSale, Stock, Users, Debtors, TaxAsset, ShortInvestment, Prepayments, Cash,
    Fund, Reserves, Contributions, Retained, Result, Adjustments, Grants,
    LongProvisions, LongDebt, DeferredTaxLiability, LongDeferrals,
    ShortProvisions, ShortDebt, Beneficiaries, Payables, TaxLiability, Deferrals,
}

internal enum IncomeLine
{
    Dues, Users, Sponsors, Grants, Sales, Aid, Stock, OwnWork, Purchases, OtherIncome,
    Staff, Services, OtherCosts, Depreciation, Releases, Provisions, Disposals,
    FinanceIncome, FinanceCost, FairValue, Exchange, Instruments, Tax, Other,
}
