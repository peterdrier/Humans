using Humans.Events.Domain;
using Humans.Base.Models.Tables;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Base.Interfaces.Caching;
using Humans.Calendar.Contracts;
using Humans.Camps.Contracts;
using Humans.Email.Contracts;
using Humans.Events.Contracts;
using Humans.Events.Data;
using Humans.Events.Filters;
using Humans.Events.Models;
using Humans.Events.Services;
using Humans.Events.ViewComponents;
using Humans.Gdpr.Contracts;
using Humans.Settings.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Humans.Audit.Contracts;
using Humans.Events.Controllers;

[assembly: Humans.Base.Demo.NoDemoStory("No demo story written yet.")]

namespace Humans.Events;

public sealed class Section :
    SectionBase,
    IUserPart,
    ICampPart,
    ISectionRoles,
    ISectionAdminNav,
    ISectionChrome,
    ISectionNav,
    ISectionPolicies,
    ISectionSettings,
    ISearchContributor
{
    IEnumerable<ChromeComponent> ISectionChrome.Components() =>
        [new(ChromeSlots.WidgetGallery, typeof(EventsGalleryViewComponent))];

    IReadOnlyList<RoleDefinition> ISectionRoles.Roles { get; } =
    [
        new(EventsRoles.EventsAdmin, "Events Admin",
            "Tastemakers of the program. They review event guide submissions, request edits, and shepherd the schedule from rough draft to ready-for-prime-time.",
            "fa-solid fa-book-open"),
    ];

    IEnumerable<UserPart> IUserPart.Parts() => [new(UserPartSlots.Profile, typeof(EventsCardViewComponent))];

    IEnumerable<CampPart> ICampPart.Parts() => [new(typeof(EventsCardViewComponent))];

    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [EventStatus.Draft] = "bg-secondary",
            [EventStatus.Pending] = "bg-warning text-dark",
            [EventStatus.Approved] = "bg-success",
            [EventStatus.Rejected] = "bg-danger",
            [EventStatus.ResubmitRequested] = "bg-info",
            [EventStatus.Withdrawn] = "bg-dark",

            [EventModerationActionType.Approved] = "bg-success",
            [EventModerationActionType.Rejected] = "bg-danger",
            [EventModerationActionType.ResubmitRequested] = "bg-info",
            [EventModerationActionType.Edited] = "bg-primary",
            [EventModerationActionType.Withdrawn] = "bg-secondary",

            [EventListingState.Active] = "bg-success",
            [EventListingState.Inactive] = "bg-secondary",
            [EventDuplicateState.PossibleDuplicate] = "bg-warning text-dark",
            [ScheduleConflictState.Conflict] = "bg-warning text-dark",
        });

        services.AddSingleton<IAuditActionContributor, EventsAuditActions>();
        services.AddSectionDbContext<EventGuideDbContext>(sentinelTable: "events");

        services.AddScoped<EventsFeatureFilter>();
        services.AddSingleton<IEventRepository, EventRepository>();

        services.AddScoped<EventsEmails>();
        services.AddScoped<EventsCaller>();
        services.AddScoped<IEmailPreviewContributor, EventsEmailPreviews>();

        services.AddKeyedScoped<IEventManagement, EventService>(CachingEventService.InnerServiceKey);
        services.AddScoped<EventService>(sp =>
            (EventService)sp.GetRequiredKeyedService<IEventManagement>(CachingEventService.InnerServiceKey));
        services.AddScoped<ICalendarFeedContributor>(sp => sp.GetRequiredService<EventService>());

        services.AddSingleton<CachingEventService>();
        services.AddSingleton<IEventManagement>(sp => sp.GetRequiredService<CachingEventService>());

        services.AddSingleton<IEventService>(sp => sp.GetRequiredService<CachingEventService>());

        // The guide settings projection carries Settings' TimeZoneId, so a Settings-side save must refresh it.
        services.AddSingleton<IEventSettingsChangeListener>(sp =>
            sp.GetRequiredService<CachingEventService>());

        // GDPR fan-out binds to the decorator, not the inner: erasure clears the
        // person's Host name on events that stay in the guide, and those rows are cached.
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<CachingEventService>());

        // Account-merge fan-out binds to the decorator too: the fold re-points the submitter
        // of cached approved events.
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<CachingEventService>());

        services.AddSingleton<ICacheStats>(sp => sp.GetRequiredService<CachingEventService>().EventCacheStats);

        // Also the hosted service that warms all four projections. Failures are logged; lazy loading still works.
        services.AddHostedService(sp => sp.GetRequiredService<CachingEventService>());
    }

    private static bool GuideEnabled(IServiceProvider services) =>
        services.GetRequiredService<IConfiguration>().GetValue<bool>("Features:Events");

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<EventsDashboardController>("Dashboard", nameof(EventsDashboardController.Index), "fa-solid fa-chart-line", EventsPolicies.Read)
                with { IsEnabled = GuideEnabled, },
            AdminLink<EventsModerationController>("Moderation", nameof(EventsModerationController.Index), "fa-solid fa-gavel", EventsPolicies.Read)
                with { IsEnabled = GuideEnabled, },
            AdminLink<EventsAdminController>("Categories", nameof(EventsAdminController.Categories), "fa-solid fa-tags", EventsPolicies.Read)
                with { IsEnabled = GuideEnabled, },
            AdminLink<EventsAdminController>("Venues", nameof(EventsAdminController.Venues), "fa-solid fa-location-dot", EventsPolicies.Read)
                with { IsEnabled = GuideEnabled, },
            AdminLink<EventsExportController>("Export", nameof(EventsExportController.Index), "fa-solid fa-file-export", EventsPolicies.Read)
                with { IsEnabled = GuideEnabled, },
        ]),
    ];

    IEnumerable<MemberNavItem> ISectionNav.Items() =>
    [
        new(
            "LinkPreview_Events_Title",
            Policy: PolicyNames.AppAccess,
            Weight: 50,
            Visible: (sp, _) => GuideEnabled(sp),
            Children:
            [
                new("Nav_BrowseEvents", Controller: "Events", Action: "Browse"),
                new("Nav_MySubmissions", Controller: "Events", Action: "MySubmissions"),
                new("Nav_MySchedule", Controller: "Events", Action: "Schedule"),
                new("", Divider: true, Policy: EventsPolicies.Read),
                new("Guide Dashboard", Controller: "EventsDashboard", Action: "Index", Policy: EventsPolicies.Read),
                new("Moderate Events", Controller: "EventsModeration", Action: "Index", Policy: EventsPolicies.Read),
                new("Export Guide", Controller: "EventsExport", Action: "Index", Policy: EventsPolicies.Read),
                new("", Divider: true, Policy: EventsPolicies.Read),
                new("Guide Settings", RawHref: "/Settings#event-guide", Policy: EventsPolicies.Manage),
                new("Guide Categories", Controller: "EventsAdmin", Action: "Categories", Policy: EventsPolicies.Read),
                new("Guide Venues", Controller: "EventsAdmin", Action: "Venues", Policy: EventsPolicies.Read),
            ]),
    ];

    void ISectionPolicies.AddPolicies(AuthorizationOptions options)
    {
        options.AddPolicy(EventsPolicies.Read, policy =>
            policy.RequireRole(EventsRoles.EventsAdmin, RoleNames.Board, RoleNames.Admin));

        options.AddPolicy(EventsPolicies.Manage, policy =>
            policy.RequireRole(EventsRoles.EventsAdmin, RoleNames.Admin));
    }

    IEnumerable<SettingsTab> ISectionSettings.Tabs() =>
    [
        new SettingsTab("event-guide", "Settings_TabEventGuide", typeof(EventGuideSettingsTabViewComponent), EventsPolicies.Manage),
    ];

    IEnumerable<SearchCategory> ISearchContributor.Categories() =>
    [
        new("Event",
            sp => sp.GetRequiredService<IStringLocalizer<EventsResource>>()["Events_Search_Category"].Value,
            "fa-solid fa-calendar-day", typeof(EventsSearchResultViewComponent), SearchEventsAsync, Weight: 40,
            IsEnabled: GuideEnabled),
    ];

    private static async Task<IReadOnlyList<SearchHit>> SearchEventsAsync(
        IServiceProvider sp, string query, CancellationToken ct) =>
        [.. (await sp.GetRequiredService<IEventService>().SearchAsync(query, int.MaxValue, ct))
            .Select(e => new SearchHit(e.EventId, e.Title, e.Score))];
}
