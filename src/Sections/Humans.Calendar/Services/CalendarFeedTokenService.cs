using Humans.Calendar.Data;
using Humans.Base.Extensions;
using Humans.Audit.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Users.Contracts;
using NodaTime;

namespace Humans.Calendar.Services;

internal sealed class CalendarFeedTokenService(ICalendarRepository repo, IAuditLogService audit)
    : ICalendarFeedTokenService, IUserDataContributor, IUserMerge
{
    public Task<Guid?> GetAsync(Guid userId, CancellationToken ct = default) => repo.GetFeedTokenAsync(userId, ct);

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
    [
        new UserDataSlice(
            CalendarFeedToken,
            new { HasFeed = await GetAsync(userId, ct) is not null })
    ];

    /// <summary>
    /// Covers the whole chain: a merge leaves <c>CreatedByUserId</c> on the archived account, and Calendar may not
    /// call Users to find those ids itself.
    /// </summary>
    public async Task<IReadOnlyList<UserDataSlice>> ContributeForIdentityChainAsync(
        Guid userId, IReadOnlyList<Guid> allUserIds, CancellationToken ct)
    {
        var ids = allUserIds.ToHashSet();
        var events = await repo.GetCreatedByAsync(ids, ct);
        return
        [
            new UserDataSlice(CalendarEventsCreated, new
            {
                Events = events
                    .Where(e => ids.Contains(e.CreatedByUserId))
                    .OrderBy(e => e.CreatedAt)
                    .Select(e => new
                    {
                        e.Title,
                        StartUtc = e.StartUtc.ToIso8601(),
                        StartDate = e.StartDate.ToInvariantDate(),
                        CreatedAt = e.CreatedAt.ToIso8601(),
                        DeletedAt = e.DeletedAt.ToIso8601()
                    })
                    .ToList(),
                OccurrenceEdits = events
                    .SelectMany(e => e.Exceptions.Where(x => ids.Contains(x.CreatedByUserId)), (e, x) => (e.Title, Edit: x))
                    .OrderBy(p => p.Edit.CreatedAt)
                    .Select(p => new
                    {
                        EventTitle = p.Title,
                        OriginalStartUtc = p.Edit.OriginalOccurrenceStartUtc.ToIso8601(),
                        OriginalDate = p.Edit.OriginalOccurrenceDate.ToInvariantDate(),
                        p.Edit.IsCancelled,
                        CreatedAt = p.Edit.CreatedAt.ToIso8601()
                    })
                    .ToList()
            })
        ];
    }

    internal const string CalendarFeedToken = "CalendarFeedToken";
    internal const string CalendarEventsCreated = "CalendarEventsCreated";

    private static readonly IReadOnlyDictionary<string, string?> Erasure =
        new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [CalendarFeedToken] = null,
            [CalendarEventsCreated] =
                "Retained: a calendar entry is a team's schedule that other people rely on, not the creator's " +
                "personal data (Peter, 2026-09-20). After erasure the creator shows as a deleted user."
        };

    public IReadOnlyDictionary<string, string?> ErasureDeclaration => Erasure;

    public Task EraseForUserAsync(Guid userId, CancellationToken ct) => repo.DeleteFeedTokenAsync(userId, ct);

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
