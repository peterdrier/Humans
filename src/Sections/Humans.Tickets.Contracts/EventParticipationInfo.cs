using NodaTime;

namespace Humans.Tickets.Contracts;

/// <summary>No record for an event means unknown.</summary>
/// <remarks>
/// Match rows to an event by <paramref name="EventSettingsId"/>. It is null only for an old row of a year with no
/// event; <paramref name="Year"/> is the event's year, kept for the member's data export.
/// <paramref name="UserId"/> is resolved forward through any account merge. <paramref name="DeclaredAt"/> is set
/// only by a self-declared <see cref="ParticipationStatus.NotAttending"/>. <paramref name="CheckedInAt"/> is the
/// first gate arrival and is never overwritten.
/// </remarks>
public sealed record EventParticipationInfo(
    Guid UserId,
    Guid? EventSettingsId,
    int Year,
    ParticipationStatus Status,
    ParticipationSource Source,
    Instant? DeclaredAt,
    Instant? CheckedInAt)
{
    public bool HasTicket => Status is ParticipationStatus.Ticketed or ParticipationStatus.Attended;

    public Instant? OnsiteSince => Status == ParticipationStatus.Attended ? CheckedInAt : null;
}
