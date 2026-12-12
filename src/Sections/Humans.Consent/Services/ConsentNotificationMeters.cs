using Humans.Auth.Contracts;
using Humans.Consent.Contracts;
using Humans.Notifications.Contracts;
using Humans.Users.Contracts;
using Microsoft.Extensions.Localization;

namespace Humans.Consent.Services;

internal sealed class ConsentNotificationMeters(
    IUserService userService,
    IConsentService consentService,
    IStringLocalizer<ConsentResource> localizer,
    ISystemRoleService roles) : INotificationMeterContributor
{
    public async Task<IReadOnlyList<NotificationMeter>> GetMetersAsync(
        Guid viewerId, CancellationToken ct = default)
    {
        var meters = new List<NotificationMeter>();
        var missing = (await consentService.GetConsentProgressAsync(viewerId, ct)).MissingVersionIds;
        if (missing.Count > 0)
        {
            meters.Add(new NotificationMeter
            {
                Title = localizer["Consent_ReviewAndConsent"],
                Audience = localizer["Consent_Meter_Personal"],
                Count = missing.Count,
                ActionUrl = "/Consent",
                Priority = 12,
                PromptKeys = missing.SelectMany(id => new[]
                {
                    (ConsentNotificationSources.LegalDocumentPublished.Name, ConsentNotificationSources.Key(id)),
                    (ConsentNotificationSources.ReConsentRequired.Name, ConsentNotificationSources.Key(id)),
                }).ToList(),
            });
        }

        if (!await roles.HasActiveRoleAsync(viewerId, ConsentRoles.ConsentAdmin, ct)) return meters;

        var reviews = await consentService.GetConsentReviewsAsync(ct);
        var pending = (await userService.GetAllUserInfosAsync(ct)).Count(u =>
            (reviews.GetValueOrDefault(u.Id) ?? ConsentReviewInfo.None()).NeedsConsentReview(u));
        if (pending > 0)
        {
            meters.Add(new NotificationMeter
            {
                Title = localizer["Consent_Meter_ReviewsPending"],
                Count = pending,
                ActionUrl = "/Consent/ReviewQueue",
                Audience = localizer["Consent_Meter_AudienceConsentAdmin"],
                Priority = 10,
            });
        }
        return meters;
    }
}
