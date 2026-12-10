using Humans.Settings.Contracts;
using Humans.Tickets.Contracts;
using Humans.Tickets.Data;
using Humans.Tickets.Domain.Checkout;
using Humans.Users.Contracts;
using Microsoft.Extensions.Options;

namespace Humans.Tickets.Services.Checkout;

/// <summary>
/// Keeps <c>EventParticipation</c> in step with the checkout tickets people hold. A live ticket (valid or offered) for
/// the event makes its holder <c>Ticketed</c>; holding none clears only a <c>TicketSync</c> <c>Ticketed</c> row, and
/// not while the vendor sync still sees a valid ticket of theirs for the same event. Where the vendor sync cannot vouch
/// (another event, or no vendor configured), only a row of someone checkout ticketed is cleared. Attended is never
/// touched, and an erased member's row is retained.
/// </summary>
internal sealed class TicketHolderParticipation(
    ITicketCheckoutRepository checkout,
    ITicketRepository vendorTickets,
    IOptions<TicketVendorSettings> vendor,
    ISettingsService settings,
    IUserService users,
    IEventParticipationManagement participations,
    ITicketService participationReads,
    ILogger<TicketHolderParticipation> logger)
{
    /// <summary>People holding a live checkout ticket for the event: the vendor sync must not clear them.</summary>
    public static async Task<IReadOnlySet<Guid>> CheckoutHoldersAsync(
        ITicketCheckoutRepository checkout, Guid eventSettingsId, CancellationToken ct = default) =>
        HolderIds((await TicketsAsync(checkout, eventSettingsId, ct)).Where(t => t.IsHeld));

    private static async Task<List<TicketCheckoutTicket>> TicketsAsync(
        ITicketCheckoutRepository checkout, Guid eventSettingsId, CancellationToken ct)
    {
        var tickets = new List<TicketCheckoutTicket>();
        foreach (var ticketing in (await checkout.ListTicketingSettingsAsync(ct)).Where(t => t.EventSettingsId == eventSettingsId))
            tickets.AddRange(await checkout.GetTicketsForSettingsAsync(ticketing.Id, ct));
        return tickets;
    }

    private static HashSet<Guid> HolderIds(IEnumerable<TicketCheckoutTicket> tickets) =>
        tickets.Select(t => t.HolderUserId).OfType<Guid>().ToHashSet();

    /// <summary>
    /// After a ticket changed hands or state. A failure is logged and left to the reconcile job's sweep, so it never
    /// undoes the change it follows.
    /// </summary>
    public async Task ReconcileHoldersAsync(Guid ticketingSettingsId, IEnumerable<Guid?> holderIds, CancellationToken ct = default)
    {
        var ids = holderIds.OfType<Guid>().ToHashSet();
        if (ids.Count == 0)
            return;
        try
        {
            if (await checkout.GetTicketingSettingsAsync(ticketingSettingsId, ct) is { } ticketing)
                await ReconcileAsync(ticketing.EventSettingsId, ids, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Participation of ticket holders {UserIds} could not be reconciled; the reconcile job retries",
                string.Join(", ", ids));
        }
    }

    /// <summary>Every event sold through Humans, every holder: heals a missed reconcile. Returns how many rows changed.</summary>
    public async Task<int> SweepAsync(CancellationToken ct = default)
    {
        var changed = 0;
        foreach (var eventSettingsId in (await checkout.ListTicketingSettingsAsync(ct)).Select(t => t.EventSettingsId).Distinct())
            changed += await ReconcileAsync(eventSettingsId, only: null, ct);
        return changed;
    }

    private async Task<int> ReconcileAsync(Guid eventSettingsId, IReadOnlySet<Guid>? only, CancellationToken ct)
    {
        var tickets = await TicketsAsync(checkout, eventSettingsId, ct);
        var held = HolderIds(tickets.Where(t => t.IsHeld));
        // Whom checkout ticketed: the holders it was just told about, or everyone who holds or held a ticket.
        var touched = only ?? HolderIds(tickets);
        var rows = (await participationReads.GetAllParticipationsAsync(ct))
            .Where(p => p.EventSettingsId == eventSettingsId)
            .ToDictionary(p => p.UserId);
        var candidates = only ?? held
            .Concat(rows.Values.Where(IsSyncTicketed).Select(p => p.UserId))
            .ToHashSet();
        // A merged-away id reads as its survivor; an erased member is left alone, their row being retained.
        var people = await users.GetUserInfosAsync(candidates.Concat(held).Concat(touched), ct);
        var heldBy = held.Select(id => people.TryGetValue(id, out var p) ? p.Id : id).ToHashSet();
        var touchedBy = touched.Select(id => people.TryGetValue(id, out var p) ? p.Id : id).ToHashSet();
        var vendorRead = false;
        IReadOnlySet<Guid>? vendorHeld = null;

        var changed = 0;
        foreach (var candidate in candidates)
        {
            people.TryGetValue(candidate, out var person);
            if (person is { IsTombstone: true })
                continue;
            var userId = person?.Id ?? candidate;
            rows.TryGetValue(userId, out var row);
            if (heldBy.Contains(userId))
            {
                // Attended is never downgraded, and a Ticketed row from any source already says it.
                if (row?.Status is ParticipationStatus.Attended or ParticipationStatus.Ticketed)
                    continue;
                await participations.RecordParticipationAsync(userId, eventSettingsId, ParticipationStatus.Ticketed, checkedInAt: null, ct);
                changed++;
            }
            else if (row is not null && IsSyncTicketed(row) && await MayClearAsync(userId))
            {
                await participations.RemoveTicketSyncParticipationAsync(userId, eventSettingsId, ct);
                changed++;
            }
        }
        return changed;

        async Task<bool> MayClearAsync(Guid userId)
        {
            if (!vendorRead)
            {
                vendorHeld = await VendorHoldersAsync(eventSettingsId, ct);
                vendorRead = true;
            }
            return vendorHeld is null ? touchedBy.Contains(userId) : !vendorHeld.Contains(userId);
        }
    }

    private static bool IsSyncTicketed(EventParticipationInfo row) =>
        row is { Status: ParticipationStatus.Ticketed, Source: ParticipationSource.TicketSync };

    /// <summary>
    /// The vendor sync's own has-a-ticket rule. Null when it cannot say: it derives participation for the active event
    /// only, and a sync-made row of another event, or from a retired vendor configuration, may still be its own.
    /// </summary>
    private async Task<IReadOnlySet<Guid>?> VendorHoldersAsync(Guid eventSettingsId, CancellationToken ct)
    {
        var options = vendor.Value;
        if (!options.IsConfigured || settings.GetActiveEventSettings()?.Id != eventSettingsId)
            return null;
        return (await vendorTickets.GetMatchedAttendeesForEventAsync(options.EventId, ct))
            .Where(a => a.Status is TicketAttendeeStatus.Valid or TicketAttendeeStatus.CheckedIn)
            .Select(a => a.MatchedUserId)
            .ToHashSet();
    }
}
