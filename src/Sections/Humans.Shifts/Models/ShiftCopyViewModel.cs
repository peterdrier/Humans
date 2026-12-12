using Humans.Shifts.Services.Dtos;

namespace Humans.Shifts.Models;

/// <summary>Null <see cref="ActiveEventName"/> means no event is active and nothing can be copied.</summary>
internal sealed record ShiftCopyViewModel(
    string? ActiveEventName,
    IReadOnlyList<CopySourceOption> Sources,
    IReadOnlyList<TeamPublishedRow> Teams,
    RotaCopyResult? Result);

internal sealed record CopySourceOption(Guid Id, string Name);

internal sealed record TeamPublishedRow(string TeamName, int Published, int Total);
