using Humans.Store.Contracts;
using NodaTime;

namespace Humans.Store.Domain;

internal sealed class Order
{
    public Guid Id { get; set; }

    /// <summary>Exactly one of this and <see cref="TeamId"/> is non-null; the service enforces it, not the DB.</summary>
    public Guid? CampSeasonId { get; set; }

    /// <summary>Non-billable department orders.</summary>
    public Guid? TeamId { get; set; }

    /// <summary>
    /// Always set on write: the camp season's year, or the active year at create for team orders. Legacy rows at
    /// <c>0</c> are repaired by the operator screen or the next add-line write; reads never repair.
    /// </summary>
    public int Year { get; set; }

    /// <summary>
    /// The Settings event the order belongs to. Null on rows written before orders carried one; those belong to the
    /// earliest event of their <see cref="Year"/> until the <c>store.event-ids</c> data migration stamps them.
    /// </summary>
    public Guid? EventSettingsId { get; set; }

    public OrderState State { get; set; } = OrderState.Open;

    /// <summary>
    /// String-stored twin of <see cref="State"/>. Every state write sets both; older rows stay null until their next
    /// state change. Readers prefer this value and fall back to <see cref="State"/> for those legacy rows.
    /// </summary>
    public OrderState? StateName { get; set; }

    public OrderState GetState() => StateName ?? State;

    public string? CounterpartyName { get; set; }
    public string? CounterpartyVatId { get; set; }
    public string? CounterpartyAddress { get; set; }
    public string? CounterpartyCountryCode { get; set; }
    public string? CounterpartyEmail { get; set; }

    public Guid? IssuedInvoiceId { get; set; }

    /// <summary>
    /// The order's one open Stripe checkout attempt: its idempotency id, session and amount. All three are set together
    /// and cleared together, when the session completes or expires.
    /// </summary>
    public Guid? CheckoutAttemptId { get; set; }
    public string? CheckoutSessionId { get; set; }
    public decimal? CheckoutAmountEur { get; set; }

    public bool HasCheckoutAttempt =>
        CheckoutAttemptId is not null || CheckoutSessionId is not null || CheckoutAmountEur is not null;

    public Instant CreatedAt { get; set; }
    public Instant UpdatedAt { get; set; }

    public ICollection<OrderLine> Lines { get; set; } = new List<OrderLine>();
    public ICollection<Payment> Payments { get; set; } = new List<Payment>();
}
