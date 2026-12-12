using Humans.Tickets.Contracts;
using Humans.Base.Interfaces.Repositories;
using Humans.Tickets.Domain;
using Humans.Tickets.Services.Dtos;

namespace Humans.Tickets.Data;

/// <summary>
/// Every method uses its own short-lived context, so returned entities are detached: mutate them and pass them back
/// to the matching write.
/// </summary>
internal interface ITicketRepository : IRepository
{
    /// <summary>The archived vendor event and last sync details, when present.</summary>
    Task<TicketSyncState?> GetSyncStateAsync(CancellationToken ct = default);

    /// <summary>The post-event hold in days, the default when unset.</summary>
    Task<int> GetPostEventHoldDaysAsync(CancellationToken ct = default);

    /// <summary>Inserts the settings row when it doesn't exist yet.</summary>
    Task SetPostEventHoldDaysAsync(int days, CancellationToken ct = default);

    Task<IReadOnlyList<TicketOrder>> GetAllOrdersWithAttendeesAsync(
        CancellationToken ct = default);

    /// <summary>As buyer or as matched attendee, so tickets transferred in are included.</summary>
    Task<IReadOnlyList<TicketAttendee>> GetAttendeesVisibleToUserAsync(Guid userId, CancellationToken ct = default);

    Task UpsertOrdersAsync(IReadOnlyList<TicketOrder> orders, CancellationToken ct = default);

    Task UpsertAttendeesAsync(IReadOnlyList<TicketAttendee> attendees, CancellationToken ct = default);

    /// <summary>Unmatched, unerased, <c>Valid</c> or <c>CheckedIn</c>, with a non-empty email.</summary>
    Task<IReadOnlyList<TicketAttendee>> GetUnmatchedActiveAttendeesAsync(
        string vendorEventId, CancellationToken ct = default);

    Task<int> CountValidAttendeesMatchedToUserAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Attendees in <c>Valid</c> or <c>CheckedIn</c> state, nulls excluded.</summary>
    Task<IReadOnlyList<string>> GetValidAttendeeEmailsAsync(CancellationToken ct = default);

    Task<IReadOnlyList<string>> GetDistinctTicketTypesAsync(CancellationToken ct = default);

    Task<IReadOnlyList<TicketOrder>> GetOrdersMatchedToUserAsync(Guid userId, CancellationToken ct = default);

    Task<IReadOnlyList<TicketAttendee>> GetAttendeesMatchedToUserAsync(Guid userId, CancellationToken ct = default);

    Task<TicketDashboardTotals> GetDashboardTotalsAsync(CancellationToken ct = default);

    Task<IReadOnlyList<PaidOrderPaymentMethodRow>> GetPaidOrderPaymentMethodsAsync(CancellationToken ct = default);

    Task<IReadOnlyList<OrderDateAndCount>> GetOrderDateAttendeeCountsAsync(CancellationToken ct = default);

    Task<IReadOnlyList<RecentOrder>> GetRecentOrdersAsync(int count, CancellationToken ct = default);

    Task<IReadOnlyList<PaidOrderSalesRow>> GetPaidOrderSalesRowsAsync(CancellationToken ct = default);

    /// <summary>Gross and processing fees, which a refund doesn't return.</summary>
    Task<IReadOnlyList<RefundedOrderRow>> GetRefundedOrderRowsAsync(CancellationToken ct = default);

    Task<IReadOnlyList<PaidAttendeeTypePriceRow>> GetPaidAttendeeTypePriceRowsAsync(CancellationToken ct = default);

    Task<IReadOnlyList<DiscountCodeOrderRow>> GetOrdersWithDiscountCodesAsync(CancellationToken ct = default);

    Task<(IReadOnlyList<OrderRow> Rows, int TotalCount)> GetOrdersPageAsync(
        string? search,
        string sortBy,
        bool sortDesc,
        int page,
        int pageSize,
        TicketPaymentStatus? filterPaymentStatus,
        string? filterTicketType,
        bool? filterMatched,
        CancellationToken ct = default);

    Task<(IReadOnlyList<AttendeeRow> Rows, int TotalCount)> GetAttendeesPageAsync(
        string? search,
        string sortBy,
        bool sortDesc,
        int page,
        int pageSize,
        string? filterTicketType,
        TicketAttendeeStatus? filterStatus,
        bool? filterMatched,
        string? filterOrderId,
        bool filterMultipleTickets,
        CancellationToken ct = default);

    Task<IReadOnlyList<AttendeeExportRow>> GetAttendeeExportDataAsync(CancellationToken ct = default);

    Task<IReadOnlyList<OrderExportRow>> GetOrderExportDataAsync(CancellationToken ct = default);

    /// <summary>Plain re-FK: tickets are unique per purchase.</summary>
    Task ReassignToUserAsync(Guid sourceUserId, Guid targetUserId, CancellationToken ct = default);

    /// <summary>
    /// Tombstones buyer and attendee name and email on the user's rows and drops <c>MatchedUserId</c>. The rows stay
    /// as sales records.
    /// </summary>
    Task<int> EraseUserPiiAsync(Guid userId, CancellationToken ct = default);
}
