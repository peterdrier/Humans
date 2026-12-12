using Humans.Base.Interfaces;

namespace Humans.Problems.Contracts;

/// <summary>Current problems visible to the caller. Check eligibility before reading section data.</summary>
public interface IProblemsFanout : IFanout
{
    /// <summary>Empty for ineligible, anonymous or system callers; cancellation propagates.</summary>
    Task<IReadOnlyList<Problem>> GetProblemsAsync(CancellationToken ct);
}

/// <summary>A live condition with a section-qualified key and a local repair destination.</summary>
public sealed record Problem(
    string Key,
    string Section,
    TileSeverity Severity,
    string Description,
    string ActionLabel,
    string ActionUrl);
