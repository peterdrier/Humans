using Humans.Notifications.Mcp;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Gdpr.Contracts;
using Humans.Notifications.Contracts;
using Humans.Notifications.Data;
using Humans.Notifications.Jobs;
using Humans.Notifications.Services;
using Humans.Notifications.ViewComponents;
using Humans.Users.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

[assembly: Humans.Base.Demo.NoDemoStory("Crosscut: filled by the actions other sections' stories take.")]

namespace Humans.Notifications;

public sealed class Section : SectionBase, ISectionChrome, ISectionJobs
{
    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddMcpServer().WithTools<NotificationsTool>();
        services.AddSectionDbContext<NotificationsDbContext>(sentinelTable: "notifications");

        services.AddSingleton<INotificationRepository, NotificationRepository>();

        services.AddSingleton<INotificationSourceContributor, RetiredNotificationSources>();
        services.AddSingleton<NotificationSourceRegistry>();
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<NotificationSourceRegistry>());

        // Only ValidateOnBuild at startup catches a regression of the emitter's DI-cycle break.
        services.AddScoped<NotificationEmitter>();
        services.AddScoped<INotificationEmitter>(sp => sp.GetRequiredService<NotificationEmitter>());
        services.AddScoped<NotificationService>();
        services.AddScoped<INotificationService>(sp => sp.GetRequiredService<NotificationService>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<NotificationService>());

        services.AddScoped<NotificationInboxService>();
        services.AddScoped<INotificationInboxService>(sp => sp.GetRequiredService<NotificationInboxService>());
        services.AddScoped<INotificationAutoResolve>(sp => sp.GetRequiredService<NotificationInboxService>());
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<NotificationInboxService>());

        services.AddScoped<NotificationMeterProvider>();
        services.AddScoped<INotificationInboxRead, NotificationInboxRead>();

        services.AddScoped<CleanupNotificationsJob>();
    }

    IEnumerable<ChromeComponent> ISectionChrome.Components() =>
        [
            new(ChromeSlots.HeaderRight, typeof(NotificationBellViewComponent)),
        ];

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        yield return new RecurringJobDescriptor(
            "notifications-cleanup", typeof(CleanupNotificationsJob), "40 4 * * *",
            "Deletes notifications dealt with over 7 days ago, information-only ones older than 30 days, and leftovers of retired features.");
    }
}
