using NodaTime;
using Humans.Gdpr.Contracts;
using Humans.Tickets.Contracts;
using Humans.Tickets.Services.Dtos;

namespace Humans.Tickets.Services;

/// <summary>Tickets-internal; other sections depend on <see cref="ITicketService"/>.</summary>
internal interface ITicketManagement : ITicketService
{
    /// <summary>Historical Ticket Tailor orders, cached separately from live checkout orders.</summary>
    Task<IReadOnlyList<TicketOrderInfo>> GetVendorTicketOrdersAsync(CancellationToken ct = default);

    /// <summary>Checkout orders that took or are taking money, read live: checkout writes never pass the decorator.</summary>
    Task<IReadOnlyList<TicketOrderInfo>> GetCheckoutTicketOrdersAsync(CancellationToken ct = default);

    Task<TicketDashboardStats> GetDashboardStatsAsync(CancellationToken ct = default);

    /// <summary>
    /// Days after an event's strike that a ticket holder's deletion waits, and after which each platform erases the
    /// event's personal data.
    /// </summary>
    Task<int> GetPostEventHoldDaysAsync(CancellationToken ct = default);

    Task SetPostEventHoldDaysAsync(int days, CancellationToken ct = default);

    Task ReassignAsync(Guid mergedFromUserId, Guid mergedToUserId, Guid actorUserId, Instant now, CancellationToken ct);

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
    Task<List<AttendeeExportRow>> GetAttendeeExportDataAsync(CancellationToken ct = default);

    /// <summary>Unordered; the export controller orders them.</summary>
    Task<List<OrderExportRow>> GetOrderExportDataAsync(CancellationToken ct = default);

    /// <summary>
    /// Unordered and dated in the org time zone; the export controller orders by purchase time.
    /// Admin only, and audits the caller: this is a bulk export of buyer identity leaving the system.
    /// </summary>
    Task<List<DonationExportRow>> GetDonationExportDataAsync(CancellationToken ct = default);

    Task<IReadOnlyList<UserDataSlice>> ContributeForUserAsync(Guid userId, CancellationToken ct);

    Task EraseForUserAsync(Guid userId, CancellationToken ct);
}
