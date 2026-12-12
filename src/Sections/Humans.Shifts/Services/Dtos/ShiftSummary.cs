namespace Humans.Shifts.Services.Dtos;

internal enum ShiftSummaryScope { Global, Team, Rota }

/// <summary>Null camp is either visible Free Camping or no visible declaration.</summary>
internal sealed record ShiftSummaryHumanRow(
    Guid UserId, string Name, Guid? CampId, string? CampName, double Hours, int Count, bool IsFreeCamping = false);

/// <summary>
/// The public campsite roster left-joined with visible totals. Rows with a null camp ID
/// group Free Camping and missing or undisclosed declarations separately.
/// </summary>
internal sealed record ShiftSummaryCampRow(
    Guid? CampId, string? CampName, int People, double Hours, int Count, bool IsFreeCamping = false);

internal sealed record ShiftSummaryTeamLink(string Name, string Slug);

internal sealed record ShiftSummaryRotaLink(Guid RotaId, string Name);

/// <summary>Rows are unsorted; the controller orders them for display.</summary>
internal sealed record ShiftSummary(
    ShiftSummaryScope Scope,
    string? TeamName,
    string? TeamSlug,
    string? RotaName,
    IReadOnlyList<ShiftSummaryHumanRow> Humans,
    IReadOnlyList<ShiftSummaryCampRow> Camps,
    IReadOnlyList<ShiftSummaryTeamLink> TeamLinks,
    IReadOnlyList<ShiftSummaryRotaLink> RotaLinks);
