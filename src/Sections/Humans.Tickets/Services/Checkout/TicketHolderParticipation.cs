using Humans.Settings.Contracts;
using Humans.Tickets.Contracts;
using Humans.Tickets.Data;
using Humans.Users.Contracts;
using Microsoft.Extensions.Options;

namespace Humans.Tickets.Services.Checkout;

/// <summary>
/// Keeps <c>EventParticipation</c> in step with the checkout tickets people hold. A live ticket (valid or offered) for
/// the event makes its holder <c>Ticketed</c>; holding none clears only a <c>TicketSync</c> <c>Ticketed</c> row, and
/// not while the vendor sync still sees a valid ticket of theirs for the same event. Attended is never touched, and an
/// erased member's row is retained.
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
        ITicketCheckoutRepository checkout, Guid eventSettingsId, CancellationToken ct = default)
    {
        var holders = new HashSet<Guid>();
        foreach (var ticketing in (await checkout.ListTicketingSettingsAsync(ct)).Where(t => t.EventSettingsId == eventSettingsId))
            holders.UnionWith((await checkout.GetTicketsForSettingsAsync(ticketing.Id, ct))
                .Where(t => t.IsHeld)
                .Select(t => t.HolderUserId)
                .OfType<Guid>());
        return holders;
    }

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
        var held = await CheckoutHoldersAsync(checkout, eventSettingsId, ct);
        var rows = (await participationReads.GetAllParticipationsAsync(ct))
            .Where(p => p.EventSettingsId == eventSettingsId)
            .ToDictionary(p => p.UserId);
        var candidates = only ?? held
            .Concat(rows.Values.Where(IsSyncTicketed).Select(p => p.UserId))
            .ToHashSet();
        // A merged-away id reads as its survivor; an erased member is left alone, their row being retained.
        var people = await users.GetUserInfosAsync(candidates.Concat(held), ct);
        var heldBy = held.Select(id => people.TryGetValue(id, out var p) ? p.Id : id).ToHashSet();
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
            else if (row is not null && IsSyncTicketed(row)
                     && !(vendorHeld ??= await VendorHoldersAsync(eventSettingsId, ct)).Contains(userId))
            {
                await participations.RemoveTicketSyncParticipationAsync(userId, eventSettingsId, ct);
                changed++;
            }
        }
        return changed;
    }

    private static bool IsSyncTicketed(EventParticipationInfo row) =>
        row is { Status: ParticipationStatus.Ticketed, Source: ParticipationSource.TicketSync };

    /// <summary>The vendor sync's own has-a-ticket rule: it derives participation for the active event only.</summary>
    private async Task<IReadOnlySet<Guid>> VendorHoldersAsync(Guid eventSettingsId, CancellationToken ct)
    {
        var options = vendor.Value;
        if (!options.IsConfigured || settings.GetActiveEventSettings()?.Id != eventSettingsId)
            return new HashSet<Guid>();
        return (await vendorTickets.GetMatchedAttendeesForEventAsync(options.EventId, ct))
            .Where(a => a.Status is TicketAttendeeStatus.Valid or TicketAttendeeStatus.CheckedIn)
            .Select(a => a.MatchedUserId)
            .ToHashSet();
    }
}
