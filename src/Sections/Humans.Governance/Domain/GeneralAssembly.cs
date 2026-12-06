using NodaTime;

namespace Humans.Governance.Domain;

/// <summary>
/// A General Assembly meeting. Its agenda items are the draft <see cref="AssemblyVote"/>s that
/// point at it, so nothing is copied when voting starts. Carries no user ids: the audit log
/// holds who created, edited and announced it.
/// </summary>
internal sealed class GeneralAssembly
{
    public Guid Id { get; init; }

    /// <summary>Shown in the org time zone.</summary>
    public Instant StartsAt { get; set; }

    public string Location { get; set; } = string.Empty;

    /// <summary>Per-culture Markdown: call times, how to join.</summary>
    public GovernanceLocalizedText Intro { get; set; } = GovernanceLocalizedText.Empty;

    /// <summary>Members see the agenda only from this moment; Board and Admin always do.</summary>
    public Instant? AnnouncedAt { get; set; }

    public Instant CreatedAt { get; init; }

    public Instant UpdatedAt { get; set; }
}
