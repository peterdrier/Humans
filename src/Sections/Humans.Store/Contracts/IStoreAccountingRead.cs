using Humans.Base.Interfaces;

namespace Humans.Store.Contracts;

/// <summary>
/// Read-only. Line amounts are the effective prices <c>/Store/Admin/Summary</c> shows, so an order's
/// <see cref="AccountingOrderLineDto.LineGross"/> rows sum to the summary's total. Orders are selected by persisted
/// year, not counterparty, so a row whose camp or team is gone is still exported as <c>(unknown camp)</c> /
/// <c>(unknown team)</c>.
/// </summary>
public interface IStoreAccountingRead : IApplicationService
{
    /// <summary>Camp and team orders.</summary>
    Task<IReadOnlyList<AccountingOrderLineDto>> GetOrderLinesAsync(int year, CancellationToken ct = default);

    /// <summary><c>Paid</c> payments only; refunds are negative.</summary>
    Task<IReadOnlyList<AccountingPaymentDto>> GetPaymentsAsync(int year, CancellationToken ct = default);

    /// <summary>
    /// Camp and team orders' audit history, read from the audit log; oldest first per order. Store admins only. It names
    /// members, so each call is audited against the caller.
    /// </summary>
    Task<IReadOnlyList<AccountingOrderHistoryDto>> GetOrderHistoryAsync(int year, CancellationToken ct = default);

    /// <summary>
    /// Camp orders of the year with their balance and, while Open, why issuing the invoice would refuse. Store admins
    /// only (Admin, Store Admin, Finance Admin): anyone else gets <see cref="Humans.Base.Authorization.AccessDeniedException"/>.
    /// Asks Holded nothing.
    /// </summary>
    Task<IReadOnlyList<AccountingCampInvoicingDto>> GetCampInvoicingAsync(int year, CancellationToken ct = default);
}
