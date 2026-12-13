using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Humans.Finance.Domain;
using Humans.Finance.Models;
using Humans.Holded.Contracts;
using NodaTime;

namespace Humans.Finance.Services;

/// <summary>
/// Pure over local mirrors, so a test seeds it directly. Among the purchase documents of suppliers no member is bound
/// to, names possible doubles (the same amount from what looks like one supplier), quotes booked as purchases, and the
/// unreconciled bank lines no SEPA payout or Pleo top-up explains. It never chooses between candidates or writes.
/// </summary>
internal static partial class SupplierRecon
{
    /// <summary>How far apart two same-amount documents may be dated and still look like one cost booked twice. A
    /// quote has no window: its invoice may come months later.</summary>
    internal const int DuplicateWindowDays = 90;

    // Legal forms and their spelled-out words: "Módulos Orly, S.L." is "Módulos Orly".
    private static readonly HashSet<string> LegalForms = new(StringComparer.Ordinal)
    {
        "sl", "slu", "sll", "sa", "sau", "scoop", "coop", "cb", "sc", "ltd", "gmbh", "bv", "srl", "inc",
        "sociedad", "limitada", "anonima", "cooperativa",
    };

    /// <summary>Every contact a member's creditor binding names, directly or by its ledger account.</summary>
    internal static HashSet<string> MemberContactIds(
        IReadOnlyList<HoldedCreditorContact> bindings, IReadOnlyList<HoldedContactDto> contacts)
    {
        var accounts = bindings.Where(b => b.SupplierAccountNum is not null)
            .Select(b => b.SupplierAccountNum!.Value).ToHashSet();
        var ids = bindings.Where(b => !string.IsNullOrEmpty(b.HoldedContactId))
            .Select(b => b.HoldedContactId).ToHashSet(StringComparer.Ordinal);
        ids.UnionWith(contacts.Where(c => c.SupplierAccountNum is { } n && accounts.Contains(n)).Select(c => c.Id));
        return ids;
    }

    /// <summary>A member's document (bound contact, or one the expense push wrote) is paid by SEPA, and a
    /// <c>Pleo-</c> one from the Pleo wallet: neither is supplier work on the bank.</summary>
    internal static List<SupplierDocVm> SupplierDocs(
        IReadOnlyList<HoldedPurchaseDocInfo> docs, IReadOnlySet<string> memberContactIds) =>
        docs.Where(d => d.ContactId is null || !memberContactIds.Contains(d.ContactId))
            .Where(d => !d.DocNumber.StartsWith(PleoBooking.NumberPrefix, StringComparison.Ordinal))
            .Where(d => d.Description?.StartsWith(ExpenseRecon.DescriptionMarker, StringComparison.Ordinal) != true)
            .Select(d => new SupplierDocVm(
                d.Id, d.DocNumber, d.ContactName, d.ContactId, d.Date, d.Total, d.PaymentsPending, d.IsApproved,
                IsProforma(d.DocNumber, d.Description, d.Notes), d.Description, d.HoldedUrl))
            .ToList();

    /// <summary>Same total, related supplier, and dated within <see cref="DuplicateWindowDays"/> unless one is a quote.
    /// Pairs chain into groups; a group shows when any of its documents is dated in <paramref name="year"/>.</summary>
    internal static List<SupplierDuplicateGroup> Duplicates(IReadOnlyList<SupplierDocVm> docs, int year)
    {
        var groups = new List<SupplierDuplicateGroup>();
        foreach (var sameAmount in docs.Where(d => d.Total != 0m).GroupBy(d => d.Total))
        {
            var list = sameAmount.ToList();
            if (list.Count < 2) continue;
            var parent = Enumerable.Range(0, list.Count).ToArray();
            int Root(int i) => parent[i] == i ? i : parent[i] = Root(parent[i]);
            for (var i = 0; i < list.Count; i++)
                for (var j = i + 1; j < list.Count; j++)
                    if (Related(list[i], list[j])) parent[Root(j)] = Root(i);

            groups.AddRange(Enumerable.Range(0, list.Count).GroupBy(Root)
                .Where(g => g.Count() > 1)
                .Select(g => g.Select(i => list[i]).ToList())
                .Where(g => g.Exists(d => d.Date.Year == year))
                .Select(g => new SupplierDuplicateGroup(sameAmount.Key, g)));
        }
        return groups;
    }

    private static bool Related(SupplierDocVm a, SupplierDocVm b)
    {
        var sameSupplier = (a.ContactId is not null && string.Equals(a.ContactId, b.ContactId, StringComparison.Ordinal))
                           || NamesRelated(a.ContactName, b.ContactName);
        if (!sameSupplier) return false;
        return a.IsProforma || b.IsProforma
               || Math.Abs(Period.Between(a.Date, b.Date, PeriodUnits.Days).Days) <= DuplicateWindowDays;
    }

    /// <summary>One name's words, legal form dropped, start the other's: "Cruz Roja" and "Cruz Roja Española".
    /// Accents, case and punctuation never count.</summary>
    internal static bool NamesRelated(string? a, string? b)
    {
        var x = NameWords(a);
        var y = NameWords(b);
        if (x.Count == 0 || y.Count == 0) return false;
        var (shorter, longer) = x.Count <= y.Count ? (x, y) : (y, x);
        return shorter.SequenceEqual(longer.Take(shorter.Count), StringComparer.Ordinal);
    }

    private static List<string> NameWords(string? name) =>
        NonWord().Replace(Fold(name).Replace(".", "", StringComparison.Ordinal), " ")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !LegalForms.Contains(w))
            .ToList();

    /// <summary>A quote, proforma or estimate, by its number, description or notes, in Spanish or English.</summary>
    internal static bool IsProforma(params string?[] texts) =>
        texts.Any(t => t is not null && QuoteWord().IsMatch(Fold(t)));

    /// <summary>Lower case, accents dropped.</summary>
    private static string Fold(string? s)
    {
        var decomposed = (s ?? "").ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>
    /// Unreconciled lines of the treasury feed, each classed once. A line our SEPA pairing names (booked, a candidate,
    /// or a whole file's line) or carrying the payout remittance is a SEPA payout; an outgoing line a settled Pleo load
    /// of the same amount claims, within <see cref="PleoBooking.MatchDays"/> days, nearest first, is a top-up. The rest
    /// are supplier work: an outgoing line lists the open supplier documents owing exactly its amount. Claims run over
    /// the whole feed, so a reconciled top-up keeps its load from claiming another line.
    /// </summary>
    internal static List<SupplierBankLine> BankLines(
        IReadOnlyList<HoldedBankMovementDto> feed,
        IReadOnlySet<string> sepaMovementIds,
        IReadOnlyList<(LocalDate Date, decimal Amount)> pleoTopUps,
        IReadOnlyList<SupplierDocVm> supplierDocs)
    {
        var topUps = pleoTopUps.ToList();
        var openByPending = supplierDocs.Where(d => d.IsApproved && d.PaymentsPending > 0m)
            .ToLookup(d => d.PaymentsPending!.Value);
        var lines = new List<SupplierBankLine>();
        foreach (var m in feed.OrderBy(m => m.Date).ThenBy(m => m.Id, StringComparer.Ordinal))
        {
            SupplierBankLineKind kind;
            if (sepaMovementIds.Contains(m.Id) || Service.RemittanceAccountNum(m.Description) is not null)
                kind = SupplierBankLineKind.SepaPayout;
            else if (m.Amount < 0m && ClaimTopUp(topUps, m))
                kind = SupplierBankLineKind.PleoTopUp;
            else
                kind = m.Amount < 0m ? SupplierBankLineKind.Outgoing : SupplierBankLineKind.Incoming;

            if (Service.IsReconciled(m)) continue;
            lines.Add(new SupplierBankLine(m.Id, m.Date, m.Amount, m.Description, m.Status, kind,
                kind == SupplierBankLineKind.Outgoing ? openByPending[-m.Amount].ToList() : []));
        }
        return lines;
    }

    private static bool ClaimTopUp(List<(LocalDate Date, decimal Amount)> topUps, HoldedBankMovementDto m)
    {
        int Gap((LocalDate Date, decimal Amount) t) => Math.Abs(Period.Between(t.Date, m.Date, PeriodUnits.Days).Days);
        var hits = topUps.Where(t => t.Amount == -m.Amount && Gap(t) <= PleoBooking.MatchDays).ToList();
        if (hits.Count == 0) return false;
        topUps.Remove(hits.MinBy(Gap));
        return true;
    }

    [GeneratedRegex(@"[^a-z0-9]+", RegexOptions.NonBacktracking)]
    private static partial Regex NonWord();

    [GeneratedRegex(@"\b(?:pro\s?-?\s?forma|presupuesto|quote|oferta|offer|estimate)s?\b", RegexOptions.NonBacktracking)]
    private static partial Regex QuoteWord();
}
