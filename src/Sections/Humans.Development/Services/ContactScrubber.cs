using Humans.Audit.Contracts;
using Humans.Users.Contracts;

namespace Humans.Development.Services;

/// <summary>
/// Blanks what real people left on a test host to be reached by: their contact fields and emergency contact.
/// The account, its names and its sign-in emails stay, so the person can keep using the host. Fake accounts
/// (personas, the demo cast) are skipped. A second run finds nothing left to blank.
/// </summary>
internal sealed class ContactScrubber(
    IUserService userService,
    IContactFieldService contactFieldService,
    IProfileEditorService profileEditor,
    IAuditLogService auditLog)
{
    public async Task<string> ScrubAsync(Guid actorUserId, CancellationToken ct = default)
    {
        var scrubbed = 0;
        var refused = 0;
        foreach (var person in await userService.GetAllUserInfosAsync(ct))
        {
            if (person.IsFake || person.IsTombstone || person.Profile is not { } profile)
                continue;

            var hasEmergencyContact = !string.IsNullOrWhiteSpace(profile.EmergencyContactName)
                || !string.IsNullOrWhiteSpace(profile.EmergencyContactPhone)
                || !string.IsNullOrWhiteSpace(profile.EmergencyContactRelationship);
            if (profile.ContactFields.Count == 0 && !hasEmergencyContact)
                continue;

            // Type zero is the retired email field, which a save keeps unless it is named.
            var retiredEmailFields = profile.ContactFields.Where(f => f.FieldType == default).Select(f => f.Id).ToList();
            var result = hasEmergencyContact
                ? await profileEditor.SaveProfileAsync(person.Id, WithoutEmergencyContact(person, profile), ct,
                    contactFields: [], removedLegacyContactFieldIds: retiredEmailFields)
                : await contactFieldService.SaveContactFieldsAsync(person.Id, [], ct, retiredEmailFields);
            if (!result.Succeeded)
            {
                refused++;
                continue;
            }

            scrubbed++;
            await auditLog.LogAsync(DevelopmentAuditActions.ContactDetailsScrubbed, AuditSubjectTypes.User, person.Id,
                "Contact fields and emergency contact blanked on a test host", actorUserId);
        }

        return refused == 0
            ? $"Real accounts with contact details blanked: {scrubbed}."
            : $"Real accounts with contact details blanked: {scrubbed}. Refused: {refused}, see the logs.";
    }

    private static ProfileSaveRequest WithoutEmergencyContact(UserInfo person, ProfileInfo profile) =>
        new(person.BurnerName, person.FirstName, person.LastName,
            profile.City, profile.CountryCode, profile.Latitude, profile.Longitude, profile.PlaceId,
            profile.Bio, profile.Pronouns, profile.ContributionInterests, profile.BoardNotes,
            profile.BirthdayMonth, profile.BirthdayDay,
            EmergencyContactName: null, EmergencyContactPhone: null, EmergencyContactRelationship: null,
            profile.NoPriorBurnExperience,
            ProfilePictureData: null, ProfilePictureContentType: null, RemoveProfilePicture: false);
}
