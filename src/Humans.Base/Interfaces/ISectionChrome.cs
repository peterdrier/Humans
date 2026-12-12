using Humans.Base.Attributes;

namespace Humans.Base.Interfaces;

/// <summary>Well-known chrome slot names. A slot with nothing in it renders nothing.</summary>
public static class ChromeSlots
{
    /// <summary>Right of the member top nav, beside the language and login partials.</summary>
    public const string HeaderRight = "header-right";

    /// <summary>Between the header and page content, on member and admin layouts.</summary>
    public const string AboveContent = "above-content";

    /// <summary>The member dashboard's contributed section area.</summary>
    public const string MemberDashboard = "member-dashboard";

    /// <summary>Live operator problems at the top of /Admin.</summary>
    public const string AdminProblems = "admin-problems";

    /// <summary>The /Admin dashboard body's contributed section area.</summary>
    public const string AdminDashboard = "admin-dashboard";

    /// <summary>The /Governance page's contributed section area, below its own cards.</summary>
    public const string GovernanceDashboard = "governance-dashboard";

    /// <summary>The profileless-account (guest) page's contributed section area.</summary>
    public const string GuestPage = "guest-page";

    /// <summary>Dropdown items in the signed-in user menu (_LoginPartial).</summary>
    public const string UserMenu = "user-menu";

    /// <summary>Just before the closing <c>&lt;/body&gt;</c> tag, for floating page-chrome widgets.</summary>
    public const string BodyEnd = "body-end";

    /// <summary>The widget gallery's fan-in area for a section's own sample cards (Debug's
    /// <c>WidgetGallery/Index</c>).</summary>
    public const string WidgetGallery = "widget-gallery";
}

/// <summary>
/// A section view component rendered into a named chrome slot. Shell renders whatever the
/// active sections contributed, so a section that is off takes its chrome with it.
/// </summary>
public sealed record ChromeComponent(string Slot, Type Component, int Weight = 0);

/// <summary>The layout-chrome components a section contributes.</summary>
[ViewComponentSlot]
public interface ISectionChrome : ISectionContribution
{
    IEnumerable<ChromeComponent> Components();
}

/// <summary>
/// The dashboard components a section contributes. Separate from <see cref="ISectionChrome"/>
/// so layout chrome and dashboard content stay separately owned files.
/// </summary>
[ViewComponentSlot]
public interface ISectionMemberDashboard : ISectionContribution
{
    IEnumerable<ChromeComponent> Components();
}
