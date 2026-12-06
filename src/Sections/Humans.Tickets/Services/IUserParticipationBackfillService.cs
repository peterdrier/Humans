using Humans.Base.Interfaces;
using Humans.Settings.Contracts;

namespace Humans.Tickets.Services;

internal interface IUserParticipationBackfillService : IApplicationService
{
    /// <summary>Events an admin can backfill, newest first; deleted ones aside.</summary>
    Task<IReadOnlyList<EventSettingsInfo>> GetEventsAsync(CancellationToken ct = default);

    /// <summary>Previews parsed rows by default; an explicit apply writes and audits changed records.</summary>
    Task<ParticipationBackfillResult> BackfillFromCsvAsync(Guid eventSettingsId, string? csvData, Guid actorUserId, CancellationToken ct = default, bool apply = false);
}

internal sealed record ParticipationBackfillResult(bool Succeeded, string Message, int Count = 0, string? PreviewCsv = null)
{
    public static ParticipationBackfillResult Success(int count, string eventName) =>
        new(true, $"Successfully backfilled {count} participation records for {eventName}.", count);

    public static ParticipationBackfillResult Failure(string message) => new(false, message);
}
