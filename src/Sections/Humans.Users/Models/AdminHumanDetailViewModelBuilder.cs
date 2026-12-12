using Humans.Users.Contracts;

namespace Humans.Users.Models;

internal static class AdminHumanDetailViewModelBuilder
{
    public static AdminHumanDetailViewModel Build(
        UserInfo info,
        IReadOnlyList<UserEmailRowSnapshot> userEmails,
        int consentCount)
    {
        var profile = info.Profile;

        return new AdminHumanDetailViewModel
        {
            UserId = info.Id,
            Email = info.Email ?? string.Empty,
            DisplayName = info.BurnerName,
            CreatedAt = info.CreatedAt,
            LastSignInAt = info.LastSignInAt,
            State = info.State,
            DeletionDate = info.IsDeletionPending ? info.EffectiveDeletionDate : null,
            AdminNotes = profile?.AdminNotes,
            PreferredLanguage = info.PreferredLanguage,
            ConsentCount = consentCount,
            Languages = ProfileLanguageDisplayViewModel.FromLanguages(profile?.Languages ?? []),
            UserEmails = userEmails
                .OrderBy(e => e.Email, StringComparer.OrdinalIgnoreCase).ToList(),
        };
    }
}
