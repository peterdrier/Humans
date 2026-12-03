using Humans.Base.Attributes;
using Humans.Base.Interfaces;
using NodaTime;

namespace Humans.Tickets.Contracts;

/// <summary>
/// The vendor port: a vendor swap is one adapter project deleted and one added. Other sections go through
/// <see cref="ITicketDiscountCodes"/>; the contracts leaf names none of this.
/// </summary>
public interface ITicketVendorService : IApplicationService
{
    Task<IReadOnlyList<VendorOrderDto>> GetOrdersAsync(
        Instant? since, string eventId, CancellationToken ct = default);

    Task<IReadOnlyList<VendorTicketDto>> GetIssuedTicketsAsync(
        Instant? since, string eventId, CancellationToken ct = default);

    /// <summary>
    /// Check-ins are a vendor resource separate from ticket status. <paramref name="since"/> filters by upload time,
    /// not scan time, so late uploads from an offline scanner are not missed.
    /// </summary>
    Task<IReadOnlyList<VendorCheckInDto>> GetCheckInsAsync(
        Instant? since, string eventId, CancellationToken ct = default);

    Task<VendorEventSummaryDto> GetEventSummaryAsync(
        string eventId, CancellationToken ct = default);

    [ExternalWrite]
    Task<IReadOnlyList<string>> GenerateDiscountCodesAsync(
        DiscountCodeSpec spec, CancellationToken ct = default);
}
