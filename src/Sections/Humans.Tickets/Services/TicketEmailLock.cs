using Humans.Tickets.Contracts;
using Humans.Users.Contracts;

namespace Humans.Tickets.Services;

/// <summary>
/// Archived Ticket Tailor orders still lock the buyer and matched attendee addresses.
/// Checkout orders and tickets name their account, never match by address, so they lock nothing.
/// </summary>
internal sealed class TicketEmailLock(ITicketService tickets) : IUserEmailLock
{
    public async Task<IReadOnlyCollection<string>> GetLockedAddressesAsync(Guid userId, CancellationToken ct = default)
    {
        var orders = (await tickets.GetTicketOrdersAsync(ct)).Where(o => !o.IsCheckout).ToList();
        return
        [
            .. orders
                        .Where(o => o.MatchedUserId == userId && !string.IsNullOrWhiteSpace(o.BuyerEmail))
                        .Select(o => o.BuyerEmail!)
,
            .. orders
                    .SelectMany(o => o.Attendees)
                    .Where(a => a.MatchedUserId == userId && !string.IsNullOrWhiteSpace(a.AttendeeEmail))
                    .Select(a => a.AttendeeEmail!),
        ];
    }
}
