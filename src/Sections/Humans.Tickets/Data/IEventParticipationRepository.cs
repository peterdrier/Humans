using Humans.Base.Interfaces.Repositories;
using Humans.Tickets.Contracts;
using Humans.Tickets.Domain;
using NodaTime;

namespace Humans.Tickets.Data;

internal interface IEventParticipationRepository : IRepository
{
    Task<IReadOnlyList<EventParticipation>> GetByUserIdAsync(Guid userId, CancellationToken ct = default);

    Task<IReadOnlyList<EventParticipation>> GetAllAsync(CancellationToken ct = default);

    /// <summary>
    /// Attended is permanent (only a missing <c>CheckedInAt</c> may be filled); <c>CheckedInAt</c> is write-once.
    /// Returns false when refused: Attended with nothing to fill.
    /// </summary>
    Task<bool> UpsertAsync(
        Guid userId, ParticipationEventKey key, ParticipationStatus status, ParticipationSource source,
        Instant? declaredAt, Instant? checkedInAt, CancellationToken ct = default);

    /// <summary>Attended back to Ticketed (TicketSync) with no arrival; false when the record is not Attended.</summary>
    Task<bool> UndoCheckInAsync(Guid userId, ParticipationEventKey key, CancellationToken ct = default);

    /// <summary>
    /// Deletes only when the source is <paramref name="requiredSource"/> and not Attended.
    /// </summary>
    Task<bool> ClearAsync(
        Guid userId, ParticipationEventKey key, ParticipationSource requiredSource,
        CancellationToken ct = default);

    /// <summary>Skips Attended records. Returns the entries that changed a record.</summary>
    Task<IReadOnlyList<(Guid UserId, ParticipationStatus Status)>> BackfillAsync(
        ParticipationEventKey key, IReadOnlyList<(Guid UserId, ParticipationStatus Status)> entries,
        CancellationToken ct = default);

    /// <summary>
    /// Per event the survivor keeps the higher status (Attended &gt; Ticketed &gt; NoShow &gt; NotAttending) and the
    /// first arrival. The source's record is removed.
    /// </summary>
    Task ReassignAsync(
        Guid sourceUserId, Guid targetUserId,
        CancellationToken ct = default);

    /// <summary>The years of rows written before events had ids.</summary>
    Task<IReadOnlyList<int>> GetUnstampedYearsAsync(CancellationToken ct = default);

    /// <summary>Gives each unstamped row of a mapped year that year's event. Returns the count stamped.</summary>
    Task<int> StampEventIdsAsync(IReadOnlyDictionary<int, Guid> eventByYear, CancellationToken ct = default);
}

/// <summary>
/// One event's rows: those stamped with <paramref name="EventSettingsId"/>, plus the unstamped rows of
/// <paramref name="Year"/> when this event owns them (the earliest of its year).
/// </summary>
internal readonly record struct ParticipationEventKey(Guid EventSettingsId, int Year, bool OwnsUnstampedRows);
