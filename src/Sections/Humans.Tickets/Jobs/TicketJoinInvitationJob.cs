using Humans.Base.Interfaces;
using Humans.Tickets.Services.Delivery;

namespace Humans.Tickets.Jobs;

internal sealed class TicketJoinInvitationJob(TicketDeliveryService delivery) : IRecurringJob
{
    public Task ExecuteAsync(CancellationToken cancellationToken = default) =>
        delivery.SendDueJoinInvitationsAsync(cancellationToken);
}
