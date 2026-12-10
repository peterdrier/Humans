using Humans.Tickets.Contracts;
using Humans.Tickets.Data;
using Humans.Tickets.Domain.Checkout;
using NodaTime;

namespace Humans.Tickets.Services.Checkout;

/// <summary>What the gate reads: the scanned ticket, and the event's tickets for its name search and report.</summary>
internal sealed class TicketGateLookup(ITicketCheckoutRepository repository, IClock clock) : ITicketGateLookup
{
    public async Task<IssuedTicketInfo?> FindIssuedTicketAsync(string? barcode, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(barcode))
            return null;
        if (await repository.GetTicketByBarcodeAsync(barcode.Trim(), ct) is not { } ticket)
            return null;
        if (await repository.GetTicketingSettingsAsync(ticket.TicketingSettingsId, ct) is not { } ticketing)
            return null;

        var parent = ticket.ParentTicketId is { } parentId ? await repository.GetTicketAsync(parentId, ct) : null;
        return ToGateInfo(ticket, parent, ticketing);
    }

    public async Task<IReadOnlyList<IssuedTicketInfo>> GetIssuedTicketsForEventAsync(
        Guid eventSettingsId, CancellationToken ct = default)
    {
        if (await repository.GetTicketingSettingsForEventAsync(eventSettingsId, ct) is not { } ticketing)
            return [];

        var tickets = await repository.GetTicketsForSettingsAsync(ticketing.Id, ct);
        var byId = tickets.ToDictionary(t => t.Id);
        return tickets
            .Select(t => ToGateInfo(t, t.ParentTicketId is { } parentId ? byId.GetValueOrDefault(parentId) : null, ticketing))
            .ToList();
    }

    private IssuedTicketInfo ToGateInfo(TicketCheckoutTicket ticket, TicketCheckoutTicket? parent, TicketingSettings ticketing)
    {
        var entryUserId = ticket.HolderUserId ?? parent?.HolderUserId;

        var now = clock.GetCurrentInstant();
        var canStillSell = !ticketing.IsClosed(now);
        // A child goes wherever its adult goes: while the adult's offer can sell, the child would be voided with it.
        var inResaleQueue = canStillSell
            && (ticket.State == TicketCheckoutTicketState.Offered || parent?.State == TicketCheckoutTicketState.Offered);
        return new IssuedTicketInfo(
            ticket.Id,
            ticketing.EventSettingsId,
            ticket.Barcode,
            ticket.HolderName,
            ticket.HolderUserId,
            entryUserId,
            Label(ticket),
            IsValid: !inResaleQueue && ticket.IsHeld,
            InResaleQueue: inResaleQueue);
    }

    /// <summary>The ticket's class or wave, prefixed with its kind unless adult.</summary>
    internal static string Label(TicketCheckoutTicket ticket)
    {
        var label = ticket.ClassLabel ?? ticket.WaveName;
        return ticket.Kind == TicketHolderKind.Adult ? label : $"{ticket.Kind} · {label}";
    }
}
