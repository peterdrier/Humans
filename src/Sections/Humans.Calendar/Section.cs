using Humans.Calendar.Mcp;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Base.Interfaces.Caching;
using Humans.Calendar.Contracts;
using Humans.Calendar.Data;
using Humans.Calendar.Services;
using Humans.Calendar.ViewComponents;
using Humans.Gdpr.Contracts;
using Humans.Users.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Humans.Audit.Contracts;

[assembly: Humans.Base.Demo.NoDemoStory("No demo story written yet.")]

namespace Humans.Calendar;

/// <summary>The keyed inner service and the Singleton decorator move as a unit.</summary>
public sealed class Section : SectionBase, ISectionChrome, ISectionNav, IUserPart
{
    IEnumerable<ChromeComponent> ISectionChrome.Components() =>
        [new(ChromeSlots.WidgetGallery, typeof(CalendarGalleryViewComponent))];

    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddMcpServer().WithTools<MyCalendarTool>();
        services.AddSingleton<IAuditActionContributor, CalendarAuditActions>();
        services.AddSectionDbContext<CalendarDbContext>(sentinelTable: "calendar_events");

        services.AddSingleton<ICalendarRepository, CalendarRepository>();
        services.AddKeyedScoped<ICalendarService, CalendarService>(
            CachingCalendarService.InnerServiceKey);

        services.AddSingleton<CachingCalendarService>();
        services.AddSingleton<ICalendarService>(sp => sp.GetRequiredService<CachingCalendarService>());
        services.AddSingleton<ICalendarQueries>(sp => sp.GetRequiredService<CachingCalendarService>());

        services.AddSingleton<ICacheStats>(sp => sp.GetRequiredService<CachingCalendarService>());
        services.AddHostedService(sp => sp.GetRequiredService<CachingCalendarService>());

        services.AddScoped<CalendarFeedTokenService>();
        services.AddScoped<ICalendarFeedTokenService>(sp => sp.GetRequiredService<CalendarFeedTokenService>());
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<CalendarFeedTokenService>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<CalendarFeedTokenService>());

        services.AddScoped<ICalFeedService>();
        services.AddScoped<IICalFeedService>(sp => sp.GetRequiredService<ICalFeedService>());
    }

    IEnumerable<MemberNavItem> ISectionNav.Items() =>
        [new("LinkPreview_Calendar_Title", Controller: "Calendar", Action: "Index", Weight: 1, IconCssClass: "fa-solid fa-calendar-days")];

    IEnumerable<UserPart> IUserPart.Parts() => [new(UserPartSlots.AdminDetail, typeof(UserCalendarViewComponent))];
}
