using Humans.Audit.Contracts;
using Microsoft.AspNetCore.Mvc;
using NodaTime;
using Microsoft.Extensions.Localization;

namespace Humans.Audit.ViewComponents;

/// <summary>The widget gallery's sample audit history.</summary>
internal sealed class AuditLogGalleryViewComponent(IStringLocalizer<AuditResource> localizer) : ViewComponent
{
    public IViewComponentResult Invoke() => View(new AuditLogComponentViewModel
    {
        Title = localizer["Audit_Gallery_SampleTitle"].Value,
        Entries =
        [
            new AuditEntry(
                Id: Guid.Empty,
                OccurredAt: Instant.FromUtc(2026, 6, 1, 12, 0),
                Action: new("CalendarEventCreated", AuditKept.RetentionPeriod),
                ActorUserId: null,
                ActorDisplayName: null,
                SubjectType: "CalendarEvent",
                SubjectId: Guid.Empty,
                PersonUserId: null,
                PersonDisplayName: null,
                TeamId: null,
                TeamName: null,
                TeamSlug: null,
                TargetId: null,
                TargetType: null,
                Description: localizer["Audit_Gallery_SampleDescription"].Value,
                Kept: AuditKept.RetentionPeriod),
        ],
    });
}
