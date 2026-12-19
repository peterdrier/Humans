using Humans.Finance.Models;
using Humans.Holded.Contracts;
using NodaTime;

namespace Humans.Finance.Services;

/// <summary>Reconciliation of journal taxes to return boxes. Box hints describe possible treatment.
/// They never determine whether a booked amount belongs in the return.</summary>
internal static class TaxWorksheet
{
    private const int SplitYear = 2026;
    private enum Part { Output, Input, Withholding, PendingWithholding, PendingVat, Excluded }
    private sealed record Line(Part Part, string Boxes, string Label, TaxPosting Posting);

    private static bool IsVat(int account) => account / 100000 is 472 or 477;
    internal static bool IsTax(int account) => IsVat(account) || account / 10000 == 4751;

    internal static IReadOnlyList<TaxBox> Boxes(decimal? output, decimal? input, decimal? withheld) =>
    [
        new("303", "27", "IVA devengado · Output VAT", output),
        new("303", "45", "IVA a deducir · Input VAT before eligibility checks", input),
        new("303", "46", "Régimen general · Book VAT before adjustments", output - input),
        new("111", "28", "Retenciones · Paid withholding candidates", withheld),
    ];

    internal static TaxFormsVm Build(TaxFormsVm period, IReadOnlyList<HoldedLedgerLineInfo> journal,
        IEnumerable<int> chart, DateTimeZone zone)
    {
        var warnings = period.Warnings.ToList();
        if (period.Year != SplitYear)
            warnings.Add($"Confirm the {period.Year} form boxes and accounts with the accountant. Ticket and bus VAT split checks only cover {SplitYear}.");
        var rows = new List<Line>();
        var invalidVat = new HashSet<int>();
        var invalidWithholding = new HashSet<int>();
        var active = new HashSet<int>();
        var grossSales = new HashSet<(int Month, int Account)>();
        var salesVat = new HashSet<(int Month, int Account)>();
        foreach (var group in journal.GroupBy(l => (Day: l.Date.InZone(zone).Date, l.EntryNumber)))
        {
            var (day, number) = group.Key;
            int quarter = Quarter(day);
            active.Add(quarter);
            var entry = group.ToList();
            if (day.Year == SplitYear)
            {
                foreach (var line in entry.Where(l => l.AccountNum is 72100001 or 75900001))
                {
                    if (line.Credit > line.Debit) grossSales.Add((day.Month, line.AccountNum));
                    if (entry.Any(l => l.AccountNum / 100000 == 477 && l.Debit != l.Credit))
                        salesVat.Add((day.Month, line.AccountNum));
                }
            }
            if (entry.Sum(l => l.Debit - l.Credit) != 0m)
            {
                // A missing line may be the only VAT or withholding posting in the entry.
                warnings.Add($"Entry {number} is out of balance. Check for missing lines. Q{quarter} VAT and withholding totals are unavailable.");
                invalidVat.Add(quarter);
                invalidWithholding.Add(quarter);
            }
            if (!entry.Any(l => IsTax(l.AccountNum))) continue;
            if (entry.Any(l => l.Debit != 0 && l.Credit != 0) ||
                entry.Select(l => l.Line).Distinct().Count() != entry.Count ||
                entry.Select(l => l.EntryId).OfType<string>().Distinct(StringComparer.Ordinal).Skip(1).Any())
            {
                warnings.Add($"Check entry {number}. Conflicting lines make the quarter totals unreliable.");
                if (entry.Any(l => IsVat(l.AccountNum))) invalidVat.Add(quarter);
                if (entry.Any(l => l.AccountNum / 10000 == 4751)) invalidWithholding.Add(quarter);
            }
            Classify(day, entry, rows);
        }

        foreach (var (month, account) in grossSales.Except(salesVat).Order())
        {
            warnings.Add($"Month {month} · {account} has sales but no related 477 posting. Check the monthly VAT split. Output VAT may be understated.");
        }
        var accounts = chart.ToHashSet();
        var hasOutput = accounts.Any(n => n / 100000 == 477);
        var hasInput = accounts.Any(n => n / 100000 == 472);
        var hasWithheld = accounts.Any(n => n / 10000 == 4751);
        if (!hasOutput || !hasInput || !hasWithheld)
            warnings.Add("A tax account is missing. Check 477, 472 and 4751 before interpreting blank boxes.");
        var quarters = new List<TaxQuarter>();
        for (var q = Quarter(period.From); q <= Quarter(period.Through!.Value); q++)
        {
            if (!active.Contains(q)) warnings.Add($"No mirrored entries in Q{q}. The year totals cannot be established.");
            var postings = rows.Where(r => Quarter(r.Posting.Day) == q).ToList();
            foreach (var review in postings.Where(r => r.Part == Part.PendingVat).DistinctBy(r => r.Posting.Entry))
            {
                invalidVat.Add(q);
                warnings.Add($"Q{q} · Check entry {review.Posting.Entry}. {review.Label}. VAT totals are unavailable.");
            }
            if (postings.Any(r => r.Part == Part.PendingWithholding))
            {
                invalidWithholding.Add(q);
                warnings.Add($"Q{q} · Check payment dates and return type for unresolved 4751 entries. Box 28 is unavailable.");
            }
            decimal? Sum(Part part, bool available) =>
                active.Contains(q) && available ? postings.Where(r => r.Part == part).Sum(r => r.Posting.Tax) : null;
            quarters.Add(new(q, Sum(Part.Output, hasOutput && !invalidVat.Contains(q)),
                Sum(Part.Input, hasInput && !invalidVat.Contains(q)),
                Sum(Part.Withholding, hasWithheld && !invalidWithholding.Contains(q))));
        }

        var detail = rows.GroupBy(r => (r.Part, r.Boxes, r.Label))
            .OrderBy(g => g.Key.Part).ThenBy(g => g.Key.Boxes, StringComparer.Ordinal)
            .Select(g =>
            {
                var postings = g.Select(r => r.Posting).OrderBy(p => p.Day).ThenBy(p => p.Entry).ToList();
                var heading = g.Key.Part switch
                {
                    Part.Output => "303 · IVA devengado",
                    Part.Input => "303 · IVA soportado",
                    Part.Withholding => "111 · Retenciones",
                    Part.PendingWithholding => "Unresolved withholding · verify before including",
                    Part.PendingVat => "Unresolved VAT · verify before including",
                    _ => "Excluded movements",
                };
                return new TaxBreakdown(heading, g.Key.Boxes, g.Key.Label,
                    postings.All(p => p.Basis.HasValue) ? postings.Sum(p => p.Basis) : null,
                    postings.Sum(p => p.Tax), postings);
            }).ToList();
        if (rows.All(r => r.Part == Part.Excluded))
            warnings.Add("No tax activity identified. Check the registers, including zero-rated operations and payments without retention.");
        decimal? Total(Func<TaxQuarter, decimal?> select) => quarters.All(q => select(q).HasValue) ? quarters.Sum(select) : null;
        return period with
        {
            Warnings = warnings,
            Boxes = Boxes(Total(q => q.Output), Total(q => q.Input), Total(q => q.Retained)),
            Breakdown = detail,
            Quarters = quarters,
        };
    }

    private static int Quarter(LocalDate day) => (day.Month - 1) / 3 + 1;

    private static void Classify(LocalDate day, List<HoldedLedgerLineInfo> entry, List<Line> rows)
    {
        var posted = entry.Where(l => l.Credit != l.Debit).ToList();
        var taxes = posted.Where(l => IsTax(l.AccountNum)).ToList();
        var possibleBoundary = (day.DayOfYear == 1 || day is { Month: 12, Day: 31 }) && posted.All(l => l.AccountNum < 60000000);
        var boundary = possibleBoundary && HasBoundaryMarker(day, posted);
        var paired = taxes.Any(l => l.AccountNum / 100000 == 477) && taxes.Any(l => l.AccountNum / 100000 == 472);
        var (settlement, vatReview) = CheckVat(posted, possibleBoundary, paired);
        var costs = posted.Where(l => l.AccountNum / 1000000 is >= 20 and <= 23 or 60 or 62).ToList();
        var cost = costs.Sum(l => l.Debit - l.Credit);
        foreach (var line in taxes)
        {
            var prefix = line.AccountNum / 100000;
            var amount = prefix == 472 ? line.Debit - line.Credit : line.Credit - line.Debit;
            var posting = new TaxPosting(day, line.EntryNumber, line.AccountNum, null, amount);
            void Add(Part part, string boxes, string label, decimal? basis = null) =>
                rows.Add(new(part, boxes, label, posting with { Basis = basis }));

            if (boundary)
            {
                Add(Part.Excluded, "—", "Opening or closing balance");
                continue;
            }
            if (line.AccountNum / 10000 == 4751)
            {
                rows.Add(ClassifyWithholding(posting, posted, taxes));
                continue;
            }
            if (settlement)
            {
                Add(Part.Excluded, "—", prefix == 477 ? "Output VAT clearing" : "Input VAT clearing");
                continue;
            }
            if (vatReview != null)
            {
                Add(Part.PendingVat, prefix == 477 ? "27?" : "45?", vatReview);
                continue;
            }
            if (paired)
            {
                decimal? estimate = costs.Count == 1 && taxes.Count == 2 && taxes.Sum(l => l.Debit - l.Credit) == 0m
                    && Rate(cost, amount) != null ? cost : null;
                if (prefix == 477) Add(Part.Output, "10/11 or 12/13", "Paired VAT · check EU acquisition or other reverse charge", estimate);
                else Add(Part.Input, "28/29, 30/31, 36/37 or 38/39", "Paired VAT · check origin, asset and deduction", estimate);
                continue;
            }
            rows.Add(prefix == 477
                ? ClassifyOutput(posting, posted, taxes.Count)
                : ClassifyInput(posting, costs, taxes.Count(t => t.AccountNum / 100000 == 472), cost));
        }
    }

    private static Line ClassifyWithholding(TaxPosting posting,
        IReadOnlyList<HoldedLedgerLineInfo> posted, IReadOnlyList<HoldedLedgerLineInfo> taxes)
    {
        var amount = posting.Tax;
        var payment = amount < 0 && posted.Any(l => Bank(l) && l.Credit > l.Debit)
            && posted.All(l => Bank(l) || l.AccountNum / 10000 == 4751);
        var wages = posted.Any(l => l.AccountNum / 100000 == 640);
        var professional = posted.Any(l => l.AccountNum / 100000 == 623);
        var rent = posted.Any(l => l.AccountNum / 100000 == 621);
        if (payment)
            return new(Part.Excluded, "—", "Withholding payment via bank", posting);
        if (rent && !wages && !professional)
            return new(Part.Excluded, "115?", "Rent withholding · review separately", posting);
        if (amount < 0)
            return new(Part.PendingWithholding, "28?", "Correction · verify payment period", posting);
        if (wages != professional && !rent && posted.Any(l => Bank(l) && l.Credit > l.Debit)
            && !posted.Any(l => l.AccountNum / 100000 is 400 or 410 or 465))
            return new(Part.Withholding, wages ? "02 / 03" : "08 / 09", wages ? "Payroll candidate" : "Professional fee candidate",
                posting with { Basis = taxes.Count(t => t.AccountNum / 10000 == 4751) == 1 ? NetDebit(posted, wages ? 640 : 623) : null });
        return new(Part.PendingWithholding, "28?", "Other or accrued · check payment date and form", posting);
    }

    private static Line ClassifyOutput(TaxPosting posting, IReadOnlyList<HoldedLedgerLineInfo> posted, int taxCount)
    {
        var amount = posting.Tax;
        if (amount < 0)
            return new(Part.Output, "14 / 15", "Output adjustment · verify credit note", posting);
        if (posting.Day.Year == SplitYear && posted.Any(l => l.AccountNum is 72100001 or 75900001 && l.Debit > l.Credit)
            && posted.All(l => l.AccountNum is 72100001 or 75900001 or 74700000 || l.AccountNum / 100000 == 477))
            return new(Part.Output, "04 / 06", "Ticket or bus VAT split · expected 10%, verify base", posting);

        var sale = posted.Where(l => l.AccountNum / 100000 is >= 700 and <= 705 or 721 or 759).ToList();
        var basis = sale.Sum(l => l.Credit - l.Debit);
        var rate = taxCount == 1 && sale.Count == 1 && basis > 0m ? Rate(basis, amount) : null;
        if (rate is { } percent)
        {
            var boxes = percent switch { 4 => "01 / 03", 10 => "04 / 06", _ => "07 / 09" };
            return new(Part.Output, boxes, $"Sale · inferred {percent}%", posting with { Basis = basis });
        }
        return new(Part.Output, "27", "Other output · check base and rate", posting);
    }

    private static Line ClassifyInput(TaxPosting posting, IReadOnlyList<HoldedLedgerLineInfo> costs, int taxCount, decimal cost)
    {
        if (posting.Tax < 0)
            return new(Part.Input, "40 / 41", "Input adjustment · verify correction", posting);
        if (costs.Count == 1 && taxCount == 1 && Rate(cost, posting.Tax) != null)
        {
            if (costs[0].AccountNum < 60000000)
                return new(Part.Input, "30 / 31", "Asset · confirm capital goods treatment", posting with { Basis = cost });
            return new(Part.Input, "28 / 29", "Current purchase · confirm domestic origin", posting with { Basis = cost });
        }
        return new(Part.Input, "45", "Other input · verify imports and deductibility", posting);
    }

    private static (bool Settlement, string? Review) CheckVat(List<HoldedLedgerLineInfo> posted, bool possibleBoundary, bool paired)
    {
        static bool Clearing(HoldedLedgerLineInfo line) => line.AccountNum / 10000 is 4700 or 4750;
        if (posted.Any(Clearing))
            return posted.All(l => IsVat(l.AccountNum) || Clearing(l))
                ? (true, null) : (false, "Possible mixed VAT settlement");
        if (posted.Any(Bank) && posted.All(l => IsTax(l.AccountNum) || Bank(l)))
            return (false, "Possible direct VAT settlement or refund");
        if (possibleBoundary)
            return (false, "Possible opening or closing balance");
        if (paired && posted.All(l => IsTax(l.AccountNum)))
            return (false, "Confirm VAT settlement or reverse charge");
        // A payment through a creditor or suspense account can look like a credit note.
        if ((NetDebit(posted, 477) > 0m || NetDebit(posted, 472) < 0m) && !posted.Any(ReversesBase))
            return (false, "VAT reduction without a clear base reversal. Check for a settlement");
        return (false, null);
    }

    private static bool ReversesBase(HoldedLedgerLineInfo line) =>
        line.AccountNum / 10000000 == 7 && line.Debit > line.Credit ||
        (line.AccountNum / 10000000 == 6 || line.AccountNum / 1000000 is >= 20 and <= 23) && line.Credit > line.Debit;

    private static bool Bank(HoldedLedgerLineInfo line) => line.AccountNum / 100000 is >= 570 and <= 576;

    private static decimal NetDebit(IEnumerable<HoldedLedgerLineInfo> lines, int prefix) =>
        lines.Where(l => l.AccountNum / 100000 == prefix).Sum(l => l.Debit - l.Credit);

    private static int? Rate(decimal basis, decimal tax)
    {
        var matches = new[] { 4, 10, 21 }.Where(p => Math.Round(basis * p / 100m, 2, MidpointRounding.AwayFromZero) == tax).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    private static bool HasBoundaryMarker(LocalDate day, List<HoldedLedgerLineInfo> lines)
    {
        var marks = lines.SelectMany(l => new[] { l.Type, l.Description }).OfType<string>()
            .Select(s => s.Trim().ToLowerInvariant()).Select(s => s.EndsWith($" {day.Year}", StringComparison.Ordinal) ? s[..^5] : s)
            .ToHashSet(StringComparer.Ordinal);
        return day.DayOfYear == 1
            ? marks.Overlaps(["opening", "apertura", "asiento de apertura", "asiento de apertura del ejercicio", "opening entry", "opening balance"])
            : marks.Overlaps(["closing", "cierre", "asiento de cierre", "asiento de cierre del ejercicio", "closing entry"]);
    }
}
