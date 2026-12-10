using Humans.Gdpr.Contracts;
using Humans.Tickets.Contracts;
using Humans.Tickets.Services.Dtos;

namespace Humans.Tickets.Services;

/// <summary>Tickets-internal; other sections depend on <see cref="ITicketService"/>.</summary>
internal interface ITicketManagement : ITicketService
{
    /// <summary>The Ticket Tailor mirror alone, current by the sync state; the slice the caching decorator keeps.</summary>
    Task<IReadOnlyList<TicketOrderInfo>> GetVendorTicketOrdersAsync(CancellationToken ct = default);

    /// <summary>Checkout orders that took or are taking money, read live: checkout writes never pass the decorator.</summary>
    Task<CheckoutTicketOrders> GetCheckoutTicketOrdersAsync(CancellationToken ct = default);

    Task<TicketDashboardStats> GetDashboardStatsAsync(CancellationToken ct = default);

    Task<BreakEvenResult> CalculateBreakEvenAsync(
        int ticketsSold,
        decimal grossRevenue,
        string currency,
        bool canAccessFinance,
        int fallbackTarget, CancellationToken ct = default);

    Task<TicketSalesAggregates> GetSalesAggregatesAsync(CancellationToken ct = default);

    Task<List<string>> GetAvailableTicketTypesAsync(CancellationToken ct = default);

    Task<CodeTrackingData> GetCodeTrackingDataAsync(string? search, CancellationToken ct = default);

    Task<OrdersPageResult> GetOrdersPageAsync(
        string? search, string sortBy, bool sortDesc,
        int page, int pageSize,
        string? filterPaymentStatus, string? filterTicketType, bool? filterMatched, CancellationToken ct = default);

    Task<AttendeesPageResult> GetAttendeesPageAsync(
        string? search, string sortBy, bool sortDesc,
        int page, int pageSize,
        string? filterTicketType, string? filterStatus, bool? filterMatched, string? filterOrderId,
        bool filterMultipleTickets = false, CancellationToken ct = default);

    Task<WhoHasntBoughtResult> GetWhoHasntBoughtAsync(
        string? search, string? filterTeam, string? filterTier, string? filterTicketStatus,
        int page, int pageSize, CancellationToken ct = default);

    /// <summary>Unordered; the export controller orders them.</summary>
    Task<List<AttendeeExportRow>> GetAttendeeExportDataAsync(Guid actorUserId, CancellationToken ct = default);

    /// <summary>Unordered; the export controller orders them.</summary>
    Task<List<OrderExportRow>> GetOrderExportDataAsync(Guid actorUserId, CancellationToken ct = default);

    /// <summary>
    /// Unordered and dated in the org time zone; the export controller orders by purchase time.
    /// Audits the actor: this is a bulk export of buyer identity leaving the system.
    /// </summary>
    Task<List<DonationExportRow>> GetDonationExportDataAsync(Guid actorUserId, CancellationToken ct = default);

    Task<IReadOnlyList<UserDataSlice>> ContributeForUserAsync(Guid userId, CancellationToken ct);

    Task EraseForUserAsync(Guid userId, CancellationToken ct);
}
