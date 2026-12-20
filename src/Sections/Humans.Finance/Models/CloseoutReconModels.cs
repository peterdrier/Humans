using Humans.Stripe.Contracts;
using NodaTime;

namespace Humans.Finance.Models;

internal enum SupplierDocPayment { Draft, Unpaid, PartlyPaid, Paid, Unknown }

/// <summary>Flags on a supplier document or duplicate group, for their badges.</summary>
internal enum SupplierDocFlag { Quote, PaidVsPending, QuoteInGroup, NamesDiffer }

/// <summary>A purchase document of a supplier no member is bound to. <paramref name="PaymentsPending"/> is null on a
/// document not re-synced since it was first mirrored.</summary>
internal sealed record SupplierDocVm(
    string Id, string DocNumber, string ContactName, string? ContactId, LocalDate Date, decimal Total, decimal? PaymentsPending,
    bool IsApproved, bool IsProforma, string? Description, string HoldedUrl)
{
    public SupplierDocPayment Payment =>
        !IsApproved ? SupplierDocPayment.Draft
        : PaymentsPending is not { } pending ? SupplierDocPayment.Unknown
        : pending <= 0m ? SupplierDocPayment.Paid
        : pending < Total ? SupplierDocPayment.PartlyPaid
        : SupplierDocPayment.Unpaid;
}

/// <summary>Documents of one supplier (or names that look like one) booked for the same amount.</summary>
internal sealed record SupplierDuplicateGroup(decimal Amount, IReadOnlyList<SupplierDocVm> Docs)
{
    /// <summary>One paid and one still owing: the payment may sit on the wrong document (a quote).</summary>
    public bool PaidVsPending =>
        Docs.Any(d => d.Payment == SupplierDocPayment.Paid)
        && Docs.Any(d => d.Payment is SupplierDocPayment.Unpaid or SupplierDocPayment.PartlyPaid);

    public bool HasProforma => Docs.Any(d => d.IsProforma);

    public bool NamesDiffer =>
        Docs.Select(d => d.ContactName.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
}

/// <summary><see cref="SepaPayout"/> and <see cref="PleoTopUp"/> are paired elsewhere and are not supplier work.</summary>
internal enum SupplierBankLineKind { SepaPayout, PleoTopUp, Outgoing, Incoming }

/// <summary>An unreconciled line of the treasury feed. <paramref name="Candidates"/> are open supplier documents
/// still owing exactly the line's amount; never chosen between.</summary>
internal sealed record SupplierBankLine(
    string MovementId, LocalDate Date, decimal Amount, string? Description, string Status,
    SupplierBankLineKind Kind, IReadOnlyList<SupplierDocVm> Candidates);

/// <summary>The supplier close-out for <paramref name="Year"/>. <paramref name="FeedUnavailable"/> says why the bank
/// lines are missing; <paramref name="FeedFrom"/> is the oldest mirrored line in the year. <paramref name="Docs"/> is
/// every supplier document, of any year.</summary>
internal sealed record SupplierReconVm(
    int Year,
    Instant? DocsSyncedAt,
    Instant? FeedSyncedAt,
    string? FeedUnavailable,
    LocalDate? FeedFrom,
    IReadOnlyList<SupplierDuplicateGroup> Duplicates,
    IReadOnlyList<SupplierDocVm> Proformas,
    IReadOnlyList<SupplierBankLine> BankLines,
    IReadOnlyList<SupplierDocVm> Docs)
{
    public IEnumerable<SupplierBankLine> ToReview =>
        BankLines.Where(l => l.Kind is SupplierBankLineKind.Outgoing or SupplierBankLineKind.Incoming);

    public int MissingInvoices =>
        BankLines.Count(l => l.Kind == SupplierBankLineKind.Outgoing && l.Candidates.Count == 0);
}

internal enum StripePayoutBankState { Matched, NotOnFeed, BeforeFeed, NoFeed }

/// <summary>A Stripe payout against the 441 ledger (a credit of its amount) and the treasury feed (an incoming line of
/// its amount), each within <see cref="Services.StripeLedgerRecon.PayoutMatchDays"/> of its arrival.</summary>
internal sealed record StripeReconPayoutVm(
    string PayoutId, decimal Amount, string Status, LocalDate ArrivalDate,
    int? LedgerEntryNumber, LocalDate? LedgerDate,
    string? BankMovementId, LocalDate? BankDate, string? BankStatus, StripePayoutBankState BankState);

/// <summary>One month: Stripe's ledger by UTC creation date, Holded's 441 lines by org-zone date. Both nets move the
/// balance the same way (Holded's Σdebit − Σcredit), so <paramref name="Difference"/> is Stripe less Holded and
/// <paramref name="RunningDifference"/> its sum from the first month either side holds.</summary>
internal sealed record StripeReconMonthVm(
    YearMonth Month, StripeMonthActivity? Stripe, decimal HoldedDebit, decimal HoldedCredit,
    decimal Difference, decimal RunningDifference)
{
    public decimal StripeNet => Stripe?.Net ?? 0m;
    public decimal HoldedNet => HoldedDebit - HoldedCredit;
}

/// <summary>One 441 account. <paramref name="Unknown"/> says why there is no Stripe side. <paramref name="ReserveHeld"/>
/// is out of Stripe's balance and, unless booked, still in Holded's. <paramref name="OpeningDifference"/> is the running
/// difference before the year's first month.</summary>
internal sealed record StripeReconAccountVm(
    int AccountNum, string Name, string? StripeAccountId, string? Unknown,
    decimal HoldedBalance, decimal? StripeBalance, decimal ReserveHeld, decimal OpeningDifference,
    IReadOnlyList<StripeReconMonthVm> Months, IReadOnlyList<StripeReconPayoutVm> Payouts)
{
    /// <summary>Stripe less Holded, as on /Finance.</summary>
    public decimal? Difference => StripeBalance - HoldedBalance;

    /// <summary>What the held reserve does not explain.</summary>
    public decimal? Unexplained => Difference + ReserveHeld;
}

internal sealed record StripeReconVm(
    int Year,
    Instant? LedgerSyncedAt,
    Instant? FeedSyncedAt,
    string? FeedUnavailable,
    IReadOnlyList<StripeReconAccountVm> Accounts);
