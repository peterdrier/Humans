namespace Humans.Shifts.Services.Dtos;

/// <summary>A non-null <see cref="Refusal"/> means nothing was written.</summary>
internal sealed record RotaCopyResult(
    string? Refusal,
    IReadOnlyList<TeamCopyOutcome> Teams,
    IReadOnlyList<DroppedShift> Dropped,
    IReadOnlyList<Guid> CreatedRotaIds)
{
    internal static RotaCopyResult Refused(string refusal) => new(refusal, [], [], []);
}

internal sealed record TeamCopyOutcome(
    Guid TeamId, string TeamName, string TeamSlug, TeamCopyStatus Status, int Rotas, int Shifts);

internal enum TeamCopyStatus
{
    Copied,
    AlreadyHasRotas,
    Inactive,
}

/// <summary>A source shift whose day falls outside its rota's period in the target event.</summary>
internal sealed record DroppedShift(string TeamName, string RotaName, int DayOffset);
