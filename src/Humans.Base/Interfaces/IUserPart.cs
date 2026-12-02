using Humans.Base.Attributes;
using Humans.Base.Enums;
using JetBrains.Annotations;

namespace Humans.Base.Interfaces;

/// <summary>
/// Well-known user-part slot names, each named by the page that hosts it. A slot with nothing
/// in it renders nothing.
/// </summary>
public static class UserPartSlots
{
    /// <summary>The shared own/other profile page (Users <c>Profile/Index</c>).</summary>
    public const string Profile = "user-profile";

    /// <summary>The right sidebar of the shared own/other profile page, own-profile only
    /// (Users <c>Profile/Index</c>).</summary>
    public const string ProfileSidebar = "user-profile-sidebar";

    /// <summary>Beside a member's name wherever a page shows their standing in the association
    /// (the member dashboard heading, profile popover and card, admin and review pages, rosters).
    /// Contributors render nothing for a plain Volunteer.</summary>
    public const string NameBadge = "name-badge";

    /// <summary>The admin human-detail page (Users <c>UsersAdmin/AdminDetail</c>).</summary>
    public const string AdminDetail = "user-admin-detail";

    /// <summary>The right sidebar of the admin human-detail page (Users <c>UsersAdmin/AdminDetail</c>).</summary>
    public const string AdminDetailSidebar = "user-admin-detail-sidebar";

    /// <summary>The applicant on a Board tier-application vote (Governance <c>BoardVoting/Detail</c>).</summary>
    public const string BoardVoteApplicant = "board-vote-applicant";

    /// <summary>The applicant on the consent review detail page (Consent <c>ConsentReviewQueue/Detail</c>).</summary>
    public const string ConsentReviewApplicant = "consent-review-applicant";

    /// <summary>The signed-in member's own account-status wall, shown for a Rejected account only
    /// (Gdpr <c>User/Status</c>).</summary>
    public const string AccountStatus = "account-status";
}

/// <summary>The arguments an <see cref="IUserPart"/> component's Invoke/InvokeAsync accepts.</summary>
[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
public sealed record UserPartArgs(Guid UserId, ProfileCardViewMode ViewMode);

/// <summary>A section-owned view component rendered into a named user-part slot.</summary>
/// <remarks>
/// The component's Invoke parameters are bound from <see cref="UserPartArgs"/> (<c>Guid userId</c>,
/// <c>ProfileCardViewMode viewMode</c>; either may be omitted). It owns authorization for any data
/// beyond the host page's own visibility and returns empty content when it has nothing to show.
/// The host supplies the target user and audience; contributors never infer them from the viewer.
/// </remarks>
public sealed record UserPart(string Slot, Type Component, int Weight = 0);

/// <summary>
/// User parts a section contributes to the slots in <see cref="UserPartSlots"/>. Returning
/// nothing is the normal case.
/// </summary>
[ViewComponentSlot(typeof(UserPartArgs))]
public interface IUserPart : ISectionContribution
{
    IEnumerable<UserPart> Parts();
}
