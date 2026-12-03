using Humans.Calendar.Data;
using Humans.Audit.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Users.Contracts;
using NodaTime;
using Humans.Base.Extensions;

namespace Humans.Calendar.Services;

internal sealed class CalendarFeedTokenService(ICalendarRepository repo, IAuditLogService audit)
    : ICalendarFeedTokenService, IUserDataContributor, IUserMerge
{
    public Task<Guid?> GetAsync(Guid userId, CancellationToken ct = default) =>
        repo.GetFeedTokenAsync(userId, ct);

    // One call, not read-then-write: two racing creates would otherwise 500 on the primary key.
    public async Task<Guid> EnsureAsync(Guid userId, CancellationToken ct = default)
    {
        var (token, created) = await repo.GetOrAddFeedTokenAsync(userId, Guid.NewGuid(), ct);
        if (created)
            await audit.LogAsync(CalendarAuditActions.CalendarFeedTokenCreated, AuditSubjectTypes.User, userId,
                "Personal calendar feed token created", userId);
        return token;
    }

    public async Task<Guid> RotateAsync(Guid userId, CancellationToken ct = default)
    {
        var token = Guid.NewGuid();
        await repo.SetFeedTokenAsync(userId, token, ct);
        await audit.LogAsync(CalendarAuditActions.CalendarFeedTokenRotated, AuditSubjectTypes.User, userId,
            "Personal calendar feed token rotated", userId);
        return token;
    }

    /// <summary>
    /// Reports whether a feed exists, never the token: it is a live credential, and export files get forwarded.
    /// </summary>
    public async Task<IReadOnlyList<UserDataSlice>> ContributeForUserAsync(Guid userId, CancellationToken ct) =>
        [new UserDataSlice(
            CalendarFeedToken,
            new { HasFeed = await GetAsync(userId, ct) is not null })];

    internal const string CalendarFeedToken = "CalendarFeedToken";
    internal const string CalendarCreatedEvents = "CalendarCreatedEvents";
    internal const string CalendarCreatedExceptions = "CalendarCreatedExceptions";

    public async Task<IReadOnlyList<UserDataSlice>> ContributeForIdentityChainAsync(
        Guid userId, IReadOnlyList<Guid> allUserIds, CancellationToken ct)
    {
        var events = await repo.GetAllAsync(ct, includeDeleted: true);
        return
        [
            new(CalendarCreatedEvents, events.Where(e => allUserIds.Contains(e.CreatedByUserId)).Select(e => new
            {
                e.Id,
                e.Title,
                e.Description,
                e.Location,
                e.LocationUrl,
                e.OwningTeamId,
                e.IsAllDay,
                StartUtc = e.StartUtc.ToIso8601(),
                EndUtc = e.EndUtc.ToIso8601(),
                StartDate = e.StartDate.ToInvariantDate(),
                EndDateExclusive = e.EndDateExclusive.ToInvariantDate(),
                e.RecurrenceRule,
                e.RecurrenceTimezone,
                RecurrenceUntilUtc = e.RecurrenceUntilUtc.ToIso8601(),
                RecurrenceUntilDate = e.RecurrenceUntilDate.ToInvariantDate(),
                e.CreatedByUserId,
                CreatedAt = e.CreatedAt.ToIso8601(),
                UpdatedAt = e.UpdatedAt.ToIso8601(),
                DeletedAt = e.DeletedAt.ToIso8601(),
            }).ToList()),
            new(CalendarCreatedExceptions, events.SelectMany(e => e.Exceptions)
                .Where(e => allUserIds.Contains(e.CreatedByUserId)).Select(e => new
                {
                    e.Id,
                    e.EventId,
                    OriginalOccurrenceStartUtc = e.OriginalOccurrenceStartUtc.ToIso8601(),
                    OriginalOccurrenceDate = e.OriginalOccurrenceDate.ToInvariantDate(),
                    e.IsCancelled,
                    OverrideStartUtc = e.OverrideStartUtc.ToIso8601(),
                    OverrideEndUtc = e.OverrideEndUtc.ToIso8601(),
                    OverrideStartDate = e.OverrideStartDate.ToInvariantDate(),
                    OverrideEndDateExclusive = e.OverrideEndDateExclusive.ToInvariantDate(),
                    e.OverrideTitle,
                    e.OverrideDescription,
                    e.OverrideLocation,
                    e.OverrideLocationUrl,
                    e.CreatedByUserId,
                    CreatedAt = e.CreatedAt.ToIso8601(),
                    UpdatedAt = e.UpdatedAt.ToIso8601(),
                }).ToList()),
        ];
    }

    private static readonly IReadOnlyDictionary<string, string?> Erasure =
        new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [CalendarFeedToken] = null,
            [CalendarCreatedEvents] = "Retained: shared calendar events are not personal data; creator links remain as deleted-user references.",
            [CalendarCreatedExceptions] = "Retained: shared calendar occurrence exceptions are not personal data; creator links remain as deleted-user references.",
        };

    public IReadOnlyDictionary<string, string?> ErasureDeclaration => Erasure;

    public Task EraseForUserAsync(Guid userId, CancellationToken ct) =>
        repo.DeleteFeedTokenAsync(userId, ct);

    /// <summary>
    /// Deletes the merged-away token rather than moving it: moving it would swap the survivor's live URL for the
    /// dead account's.
    /// </summary>
    public Task ReassignAsync(
        Guid mergedFromUserId,
        Guid mergedToUserId,
        Guid actorUserId,
        Instant now,
        CancellationToken ct) =>
        repo.DeleteFeedTokenAsync(mergedFromUserId, ct);
}
