using Humans.Base.Attributes;
using Humans.Base.Interfaces;

namespace Humans.Tickets.Contracts;

/// <summary>
/// The vendor port: a vendor swap is one adapter project deleted and one added. Other sections go through
/// <see cref="ITicketDiscountCodes"/>; the contracts leaf names none of this.
/// </summary>
public interface ITicketVendorService : IApplicationService
{
    Task<VendorEventSummaryDto> GetEventSummaryAsync(
        string eventId, CancellationToken ct = default);

    [ExternalWrite]
    Task<IReadOnlyList<string>> GenerateDiscountCodesAsync(
        DiscountCodeSpec spec, CancellationToken ct = default);
}
