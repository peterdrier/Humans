using Humans.Tickets.Contracts;

namespace Humans.Tickets.Services;

internal interface IEventParticipationManagement : ITicketWrite
{
    /// <summary>The member declares they are not attending the event. Refused (false) once
    /// they are Attended; a ticket held later overrides the declaration.</summary>
    Task<bool> DeclareNotAttendingAsync(Guid userId, Guid eventSettingsId, CancellationToken ct = default);

    /// <summary>Undo the member's own NotAttending declaration. Only a UserDeclared NotAttending record
    /// is removed; returns false otherwise.</summary>
    Task<bool> UndoNotAttendingAsync(Guid userId, Guid eventSettingsId, CancellationToken ct = default);

    /// <summary>Remove a TicketSync Ticketed record once the member holds no valid ticket.</summary>
    Task RemoveTicketSyncParticipationAsync(Guid userId, Guid eventSettingsId, CancellationToken ct = default);

    /// <summary>Bulk import of historical participation after admin confirmation; each changed record is
    /// audited as <c>ParticipationBackfilled</c> with the admin as actor. Returns the count changed.</summary>
    Task<int> BackfillParticipationsAsync(
        Guid eventSettingsId, IReadOnlyList<(Guid UserId, ParticipationStatus Status)> entries, Guid actorUserId,
        CancellationToken ct = default);
}
