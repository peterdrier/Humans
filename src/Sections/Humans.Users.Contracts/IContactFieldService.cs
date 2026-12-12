
namespace Humans.Users.Contracts;

public interface IContactFieldService
{
    /// <summary>Filtered to what the caller may see. Served from the <c>UserInfo</c> cache.</summary>
    Task<IReadOnlyList<ContactFieldDto>> GetVisibleContactFieldsAsync(
        Guid userId,
        CancellationToken cancellationToken = default);

    /// <summary>Every field, for the owner's editor.</summary>
    Task<IReadOnlyList<ContactFieldEditDto>> GetAllContactFieldsAsync(
        Guid userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Validates phone prefixes before any write, returning a structured refusal on invalid input.
    /// Upserts and deletes the current fields. Historical email fields stay unless listed in
    /// <paramref name="removedLegacyContactFieldIds"/>.
    /// </summary>
    Task<ProfileEditResult> SaveContactFieldsAsync(
        Guid userId,
        IReadOnlyList<ContactFieldEditDto> fields,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<Guid>? removedLegacyContactFieldIds = null);

    /// <summary>
    /// How much of <paramref name="ownerUserId"/>'s contact details the caller sees: everything for the owner, the
    /// Board, Admins, Teams Admins and Consent Admins; otherwise by shared team.
    /// </summary>
    Task<ContactFieldVisibility> GetViewerAccessLevelAsync(
        Guid ownerUserId,
        CancellationToken cancellationToken = default);
}
