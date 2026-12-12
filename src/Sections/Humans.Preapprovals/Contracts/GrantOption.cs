using NodaTime;

namespace Humans.Preapprovals.Contracts;

/// <summary>
/// Nothing outside Preapprovals learns what a program is beyond its name and managers. <see cref="ClaimableToday"/>
/// is Open with the claim deadline not yet passed (org time zone).
/// </summary>
public sealed record GrantOption(
    Guid Id,
    Guid HolderUserId,
    IReadOnlyList<Guid> ManagerUserIds,
    string ProgramName,
    string? Label,
    decimal MaxAmount,
    int HoldedAccountNumber,
    string HoldedAccountId,
    LocalDate ClaimBy,
    GrantStatus Status,
    bool ClaimableToday)
{
    /// <summary>The owning report and prompt identity when a revoked grant needs correction in Expenses.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public (Guid ReportId, string Source, string SourceKey)? CorrectionPrompt { get; init; }
}
