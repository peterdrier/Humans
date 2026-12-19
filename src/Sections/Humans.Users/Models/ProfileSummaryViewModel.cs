using NodaTime;

namespace Humans.Users.Models;

/// <summary>Compact profile summary for inline display ("baseball card").</summary>
internal sealed class ProfileSummaryViewModel
{
    public Guid UserId { get; set; }
    public string? Email { get; set; }
    public string? PreferredLanguage { get; set; }
    public string? MembershipStatus { get; set; }
    public Instant? MemberSince { get; set; }
    public Instant? LastSignIn { get; set; }
    public string? City { get; set; }
    public string? CountryCode { get; set; }
    public bool IsSuspended { get; set; }
    public List<string> Teams { get; set; } = [];

    /// <summary>
    /// Hidden teams, popover only and only for TeamsAdmin/Board/Admin viewers; kept apart from
    /// <see cref="Teams"/> so they render below a separator.
    /// </summary>
    public List<string> HiddenTeams { get; set; } = [];

    public IReadOnlyList<ProfileLanguageDisplayViewModel> Languages { get; set; } = [];

    /// <summary>Active-season camp name when visible to the viewer.</summary>
    public string? CampName { get; set; }

    /// <summary>Ordered roles for the visible camp.</summary>
    public IReadOnlyList<string> CampRoles { get; set; } = [];

    /// <summary>Whether the viewer can see a Free Camping declaration.</summary>
    public bool IsFreeCamping { get; set; }

    /// <summary>
    /// The legal name, under the burner name. Set only where the viewer proved the account is their own
    /// (the merge page); everywhere else it stays null and nothing renders.
    /// </summary>
    public string? LegalName { get; set; }

    /// <summary>
    /// False for inline summaries whose referenced user or Profile row is unavailable.
    /// The hover-popover endpoint requires a Profile and returns 404 without one.
    /// </summary>
    public bool HasProfile { get; set; } = true;
}

/// <summary>Why an account is not in full standing, shown with <c>&lt;status-badge&gt;</c>.</summary>
internal enum AccountBadge
{
    Suspended,
    Pending,
}
