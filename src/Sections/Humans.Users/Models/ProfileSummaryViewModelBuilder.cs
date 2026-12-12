using Humans.Teams.Contracts;
using Humans.Camps.Contracts;
using Humans.Users.Contracts;

namespace Humans.Users.Models;

internal static class ProfileSummaryViewModelBuilder
{
    public static ProfileSummaryViewModel BuildWithProfile(
        UserInfo info,
        IReadOnlyList<TeamMembership> memberships,
        CampingInfo? camping = null)
    {
        var profile = info.Profile!;

        var orderedMemberships = memberships
            .OrderBy(m => m.TeamName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new ProfileSummaryViewModel
        {
            UserId = info.Id,
            Email = info.Email,
            PreferredLanguage = info.PreferredLanguage,
            MembershipStatus = info.IsSuspended ? "Suspended"
                : info.State == UserState.Active ? "Active" : "Pending",
            City = profile.City,
            CountryCode = profile.CountryCode,
            IsSuspended = info.IsSuspended,
            Teams = orderedMemberships.Where(m => !m.IsHidden).Select(m => m.TeamName).ToList(),
            HiddenTeams = orderedMemberships.Where(m => m.IsHidden).Select(m => m.TeamName).ToList(),
            Languages = ProfileLanguageDisplayViewModel.FromLanguages(profile.Languages),
            CampName = camping?.CampName,
            IsFreeCamping = camping is { CampId: null },
            CampRoles = camping?.Roles
                .OrderBy(role => role.SortOrder)
                .ThenBy(role => role.Name, StringComparer.OrdinalIgnoreCase)
                .Select(role => role.Name)
                .ToList() ?? []
        };
    }
}
