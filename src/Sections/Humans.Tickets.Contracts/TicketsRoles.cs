namespace Humans.Tickets.Contracts;

/// <summary>Tickets' grantable role. Declared to Auth by Tickets' <c>Section</c>.</summary>
public static class TicketsRoles
{
    /// <summary>
    /// Tickets Admin: manages the ticketing platforms and the TicketTailor integration, triggers syncs, generates discount codes and exports
    /// ticket data.
    /// </summary>
    public const string TicketsAdmin = "TicketsAdmin";
}
