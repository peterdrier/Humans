using Humans.Base.Interfaces;
using NodaTime;

namespace Humans.Stripe.Contracts;

/// <summary>Reads of the local Stripe mirror. Never calls Stripe: figures are as of each account's last sweep.</summary>
public interface IStripeMirrorService : IApplicationService
{
    /// <summary>Each mirrored account's EUR balance as Stripe last reported it. An account with no mirrored EUR
    /// balance (never swept, or holding only other currencies) is absent, never a zero.</summary>
    Task<IReadOnlyList<StripeAccountBalance>> GetEurBalancesAsync(CancellationToken ct = default);

    /// <summary>Each mirrored account's EUR ledger summed per UTC calendar month of creation, and its EUR payouts, for
    /// reconciling against the books. Unordered. An account with no EUR transaction or payout is absent.</summary>
    Task<IReadOnlyList<StripeAccountActivity>> GetAccountActivityAsync(CancellationToken ct = default);
}

/// <summary><paramref name="AccountId"/> is Stripe's <c>acct_…</c> id. <paramref name="SyncedAt"/> is when the sweep
/// that read it ran.</summary>
public sealed record StripeAccountBalance(
    string AccountId, decimal AvailableEur, decimal PendingEur, Instant SyncedAt)
{
    public decimal TotalEur => AvailableEur + PendingEur;
}

/// <summary><paramref name="ReserveHeldEur"/> is the risk reserve held back today, already out of the balance.</summary>
public sealed record StripeAccountActivity(
    string AccountId,
    decimal ReserveHeldEur,
    IReadOnlyList<StripeMonthActivity> Months,
    IReadOnlyList<StripePayoutInfo> Payouts);

/// <summary>One month of an account's EUR ledger, signed as it moves the balance: <paramref name="Fees"/> is a
/// positive cost, refunds, payouts and a reserve hold negative. <paramref name="Other"/> is every other reporting
/// category (adjustments, disputes, minimum-balance holds), so <see cref="Net"/> is the month's whole net.</summary>
public sealed record StripeMonthActivity(
    int Year, int Month, decimal Charges, decimal Fees, decimal Refunds, decimal Reserves, decimal Payouts,
    decimal Other)
{
    public decimal Net => Charges - Fees + Refunds + Reserves + Payouts + Other;
}

/// <summary>A payout as Stripe last reported it; <paramref name="AmountEur"/> is positive for money sent to the bank.
/// <paramref name="Status"/> is Stripe's, verbatim (<c>paid</c>, <c>in_transit</c>, <c>failed</c>…).</summary>
public sealed record StripePayoutInfo(
    string Id, decimal AmountEur, string Status, bool Automatic, LocalDate ArrivalDate);
