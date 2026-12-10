using Humans.Audit.Contracts;
using Humans.Base.Extensions;
using Humans.Gdpr.Contracts;
using Humans.Settings.Contracts;
using Humans.Tickets.Contracts;
using Humans.Tickets.Data;
using Humans.Tickets.Domain;
using Humans.Users.Contracts;
using NodaTime;

namespace Humans.Tickets.Services;

internal sealed class EventParticipationService(
    IEventParticipationRepository repo,
    ITicketService tickets,
    ISettingsService settingsService,
    IAuditLogService audit,
    IClock clock,
    ILogger<EventParticipationService> logger)
    : IEventParticipationManagement, IUserDataContributor, IUserMerge
{
    internal const string EventParticipationsSlice = "EventParticipations";

    public async Task<bool> DeclareNotAttendingAsync(Guid userId, Guid eventSettingsId, CancellationToken ct = default)
    {
        var (_, key) = await KeyForAsync(eventSettingsId, ct);
        var written = await repo.UpsertAsync(
            userId, key, ParticipationStatus.NotAttending, ParticipationSource.UserDeclared,
            declaredAt: clock.GetCurrentInstant(), checkedInAt: null, ct);

        if (!written)
        {
            logger.LogWarning(
                "Cannot declare NotAttending for user {UserId} event {EventSettingsId} — already Attended",
                userId, eventSettingsId);
            return false;
        }

        logger.LogInformation("User {UserId} declared NotAttending for event {EventSettingsId}", userId, eventSettingsId);
        return true;
    }

    public async Task<bool> UndoNotAttendingAsync(Guid userId, Guid eventSettingsId, CancellationToken ct = default)
    {
        var (_, key) = await KeyForAsync(eventSettingsId, ct);
        var current = (await repo.GetByUserIdAsync(userId, ct)).FirstOrDefault(p => Matches(p, key));
        if (current is not { Status: ParticipationStatus.NotAttending, Source: ParticipationSource.UserDeclared })
        {
            logger.LogWarning(
                "Cannot undo NotAttending for user {UserId} event {EventSettingsId} — status is {Status} from {Source}",
                userId, eventSettingsId, current?.Status, current?.Source);
            return false;
        }

        var removed = await repo.ClearAsync(userId, key, ParticipationSource.UserDeclared, ct);
        if (removed)
            logger.LogInformation(
                "User {UserId} undid NotAttending declaration for event {EventSettingsId}", userId, eventSettingsId);
        return removed;
    }

    public async Task RecordParticipationAsync(
        Guid userId, Guid eventSettingsId, ParticipationStatus status, Instant? checkedInAt,
        CancellationToken ct = default)
    {
        var (_, key) = await KeyForAsync(eventSettingsId, ct);
        await repo.UpsertAsync(
            userId, key, status, ParticipationSource.TicketSync,
            declaredAt: null, checkedInAt, ct);
    }

    public async Task<bool> UndoCheckInAsync(Guid userId, Guid eventSettingsId, CancellationToken ct = default)
    {
        var (_, key) = await KeyForAsync(eventSettingsId, ct);
        return await repo.UndoCheckInAsync(userId, key, ct);
    }

    public async Task RemoveTicketSyncParticipationAsync(Guid userId, Guid eventSettingsId, CancellationToken ct = default)
    {
        var (_, key) = await KeyForAsync(eventSettingsId, ct);
        await repo.ClearAsync(userId, key, ParticipationSource.TicketSync, ct);
    }

    public async Task<int> BackfillParticipationsAsync(
        Guid eventSettingsId, IReadOnlyList<(Guid UserId, ParticipationStatus Status)> entries, Guid actorUserId,
        CancellationToken ct = default)
    {
        var (evt, key) = await KeyForAsync(eventSettingsId, ct);
        var changed = await repo.BackfillAsync(key, entries, ct);
        foreach (var (userId, status) in changed)
        {
            await audit.LogAsync(TicketsAuditActions.ParticipationBackfilled, AuditSubjectTypes.User, userId,
                $"Recorded {status} participation for {evt.EventName} from admin backfill.", actorUserId);
        }

        logger.LogInformation(
            "Backfilled {Count} participation records for event {EventSettingsId}", changed.Count, eventSettingsId);
        return changed.Count;
    }

    private async Task<(EventSettingsInfo Event, ParticipationEventKey Key)> KeyForAsync(
        Guid eventSettingsId, CancellationToken ct)
    {
        var events = await settingsService.GetAllEventSettingsAsync(ct);
        var evt = events.FirstOrDefault(e => e.Id == eventSettingsId)
            ?? throw new InvalidOperationException($"Event {eventSettingsId} does not exist.");
        var owner = PickEventForYear(events, evt.Year);
        return (evt, new ParticipationEventKey(evt.Id, evt.Year, owner?.Id == evt.Id));
    }

    private static bool Matches(EventParticipation row, ParticipationEventKey key) =>
        row.EventSettingsId == key.EventSettingsId
        || (key.OwnsUnstampedRows && row.EventSettingsId is null && row.Year == key.Year);

    /// <summary>
    /// The event an unstamped row of <paramref name="year"/> belongs to: the earliest of that year by gate opening,
    /// deleted ones aside. Null when the year has no event; such rows stay unstamped.
    /// </summary>
    internal static EventSettingsInfo? PickEventForYear(IReadOnlyList<EventSettingsInfo> events, int year) =>
        events
            .Where(e => e.Year == year && e.Status != EventSettingsStatus.Deleted)
            .OrderBy(e => e.GateOpeningDate)
            .FirstOrDefault();

    /// <summary>Each year with unstamped rows and the event they will get; years with no event are left out.</summary>
    internal async Task<IReadOnlyList<(int Year, EventSettingsInfo Event)>> GetEventIdPlanAsync(CancellationToken ct = default)
    {
        var events = await settingsService.GetAllEventSettingsAsync(ct);
        return
        [
            .. (await repo.GetUnstampedYearsAsync(ct))
            .Order()
            .Select(year => (Year: year, Event: PickEventForYear(events, year)))
            .Where(p => p.Event is not null)
            .Select(p => (p.Year, p.Event!))
        ];
    }

    internal async Task<int> StampEventIdsAsync(CancellationToken ct = default) =>
        await repo.StampEventIdsAsync(
            (await GetEventIdPlanAsync(ct)).ToDictionary(p => p.Year, p => p.Event.Id), ct);

    public async Task ReassignAsync(
        Guid mergedFromUserId, Guid mergedToUserId, Guid actorUserId, Instant now, CancellationToken ct)
    {
        _ = actorUserId;
        _ = now;
        await repo.ReassignAsync(mergedFromUserId, mergedToUserId, ct);
    }

    public async Task<IReadOnlyList<UserDataSlice>> ContributeForUserAsync(Guid userId, CancellationToken ct)
    {
        var rows = await tickets.GetParticipationsAsync(userId, ct);
        return
        [
            new UserDataSlice(EventParticipationsSlice, rows.OrderBy(ep => ep.Year).Select(ep => new
            {
                ep.Year,
                ep.EventSettingsId,
                Status = ep.Status.ToString(),
                Source = ep.Source.ToString(),
                DeclaredAt = ep.DeclaredAt.ToIso8601(),
                CheckedInAt = ep.CheckedInAt.ToIso8601(),
            }).ToList()),
        ];
    }

    // Retained as Users declared it: Users' erasure never touched these rows either.
    private static readonly IReadOnlyDictionary<string, string?> Erasure =
        new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [EventParticipationsSlice] =
                "Retained: the year and status of each participation, keyed to the tombstoned " +
                "user id, is the association's register of who was a member in which year — " +
                "Ley Orgánica 1/2002 Art. 14, GDPR Art. 17(3)(b). It carries no identity fields.",
        };

    public IReadOnlyDictionary<string, string?> ErasureDeclaration => Erasure;

    /// <summary>Nothing to erase: the slice is retained (see <see cref="ErasureDeclaration"/>).</summary>
    public Task EraseForUserAsync(Guid userId, CancellationToken ct) => Task.CompletedTask;
}
