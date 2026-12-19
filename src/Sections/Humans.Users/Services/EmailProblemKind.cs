namespace Humans.Users.Services;

internal enum EmailProblemKind
{
    MultipleIsPrimary = 1,
    ZeroIsPrimary = 3,
    Unverified = 6,
    OrphanUserEmail = 7,
    GhostExternalLogins = 8,
    LegacyIdentityEmailNotInUserEmails = 9,
    DomainNotFound = 10,
    DomainHasNoMailServer = 11,
    DomainLookupFailed = 12,
}
