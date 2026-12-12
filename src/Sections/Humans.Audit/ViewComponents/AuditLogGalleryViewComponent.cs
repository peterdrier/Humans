using Humans.Audit.Contracts;
using Microsoft.AspNetCore.Mvc;
using NodaTime;

namespace Humans.Audit.ViewComponents;

/// <summary>The widget gallery's sample audit history.</summary>
internal sealed class AuditLogGalleryViewComponent : ViewComponent
{
    public IViewComponentResult Invoke() => View(new AuditLogComponentViewModel
    {
        Title = "Sample audit history",
        Entries =
        [
            new AuditEntry(
                Id: Guid.Empty,
                OccurredAt: Instant.FromUtc(2026, 6, 1, 12, 0),
                Action: new("SampleCalendarEventCreated", AuditKept.RetentionPeriod),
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
                Description: "Sample calendar event created",
                Kept: AuditKept.RetentionPeriod),
        ],
    });
}
