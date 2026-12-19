using Humans.Problems.Contracts;
using Humans.Permissions.Contracts;
using System.Globalization;
using Humans.Base.Authorization;
using Humans.Base.Hosting;
using Humans.Audit.Contracts;
using Humans.Base.Interfaces;
using Humans.Base.Interfaces.Caching;
using Humans.Base.Models.Tables;
using Humans.Calendar.Contracts;
using Humans.Email.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Google.Contracts;
using Humans.Users.Contracts;
using Humans.Workgroups.Authorization;
using Humans.Workgroups.Data;
using Humans.Workgroups.Domain;
using Humans.Workgroups.Jobs;
using Humans.Workgroups.Models;
using Humans.Workgroups.Services;
using Humans.Workgroups.Services.Contributors;
using Humans.Workgroups.ViewComponents;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Humans.Notifications.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NodaTime;
using Humans.Workgroups.Controllers;

[assembly: Humans.Base.Demo.NoDemoStory("No demo story written yet.")]

namespace Humans.Workgroups;

public sealed class Section :
    SectionBase,
    ISectionAdminNav,
    ISectionAdminTiles,
    ISectionChrome,
    ISectionJobs,
    ISectionMemberDashboard,
    ISectionThingsToDo
{
    private static readonly AdminNavItem RegisterLink =
        AdminLink<WorkgroupsAdminController>("Workgroups", nameof(WorkgroupsAdminController.Index), "fa-solid fa-people-group", PolicyNames.BoardOrAdmin);

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() => [AdminGroup([RegisterLink])];

    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IAuditActionContributor, WorkgroupsAuditActions>();
        services.AddSingleton<INotificationSourceContributor, WorkgroupsNotificationSources>();
        services.AddSectionDbContext<WorkgroupsDbContext>(sentinelTable: "workgroups");

        services.AddSingleton<IWorkgroupRepository, WorkgroupRepository>();

        services.AddKeyedScoped<IWorkgroupService, WorkgroupService>(CachingWorkgroupService.InnerServiceKey);
        services.AddSingleton<CachingWorkgroupService>();
        services.AddSingleton<IWorkgroupService>(sp => sp.GetRequiredService<CachingWorkgroupService>());
        services.AddSingleton<IOwnerKind>(sp => sp.GetRequiredService<CachingWorkgroupService>());
        services.AddSingleton<IPermissionSource>(sp => sp.GetRequiredService<CachingWorkgroupService>());
        services.AddSingleton<IEntityNameContributor>(sp => sp.GetRequiredService<CachingWorkgroupService>());

        // The GDPR and merge fan-outs bind to the decorator: erasure and the merge fold change cached rows.
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<CachingWorkgroupService>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<CachingWorkgroupService>());

        services.AddSingleton<ICacheStats>(sp => sp.GetRequiredService<CachingWorkgroupService>().RegisterCacheStats);

        services.AddScoped<IProblemsFanout, WorkgroupProblems>();
        services.AddScoped<INotificationMeterContributor, WorkgroupNotificationMeters>();

        services.AddScoped<ICalendarFeedContributor, WorkgroupCalendarContributor>();
        services.AddScoped<IGoogleDriveAccessSource, WorkgroupDriveAccessSource>();
        services.AddScoped<IGoogleGroupMembershipSource, WorkgroupGoogleGroupSource>();

        services.AddScoped<IAuthorizationHandler, WorkgroupAuthorizationHandler>();

        services.AddScoped<WorkgroupRhythmJob>();

        services.AddScoped<WorkgroupsEmails>();
        services.AddScoped<IEmailPreviewContributor, WorkgroupsEmailPreviews>();

        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [WorkgroupStatus.Applied] = "bg-warning text-dark",
            [WorkgroupStatus.Referred] = "bg-info text-dark",
            [WorkgroupStatus.Active] = "bg-success",
            [WorkgroupStatus.Refused] = "bg-secondary",
            [WorkgroupStatus.Withdrawn] = "bg-dark",
            [WorkgroupStatus.Dormant] = "bg-secondary",
            [WorkgroupDocumentStatus.Draft] = "bg-secondary",
            [WorkgroupDocumentStatus.Published] = "bg-primary",
            [WorkgroupDocumentStatus.Delivered] = "bg-success",
            [WorkgroupDisposition.Accepted] = "bg-success",
            [WorkgroupDisposition.Declined] = "bg-danger",
            [WorkgroupDisposition.Deferred] = "bg-warning text-dark",
            [WorkgroupDisposition.Noted] = "bg-secondary",
            [WorkgroupCommentDisposition.Pending] = "bg-warning text-dark",
            [WorkgroupCommentDisposition.Accepted] = "bg-success",
            [WorkgroupCommentDisposition.Rejected] = "bg-secondary",
            [WorkgroupCommentDisposition.Incorporated] = "bg-success",
            [WorkgroupCommentDisposition.Noted] = "bg-info text-dark",
            [WorkgroupFlag.Sensitive] = "bg-secondary",
            [WorkgroupFlag.OpenForComment] = "bg-warning text-dark",
            [WorkgroupFlag.UpdateDue] = "bg-warning text-dark",
            [WorkgroupFlag.RegistrationOverdue] = "bg-danger",
        });
    }

    IEnumerable<AdminTile> ISectionAdminTiles.Tiles() =>
    [
        new AdminTile("workgroups.queue", "Workgroups", QueueAsync,
            Policy: PolicyNames.BoardOrAdmin, Weight: 55)
        {
            Tools = [RegisterLink with { Label = "View register" }],
        },
    ];

    private static async ValueTask<AdminTileValue?> QueueAsync(IServiceProvider sp, CancellationToken ct)
    {
        var register = await sp.GetRequiredService<IWorkgroupService>().GetRegisterAsync(ct);
        var now = sp.GetRequiredService<IClock>().GetCurrentInstant();

        var pending = register.Count(w => w.Status is WorkgroupStatus.Applied or WorkgroupStatus.Referred);
        var awaiting = register.Sum(w => w.AwaitingDisposition().Count());
        var overdue = register.Count(w => w.IsRegistrationOverdue(now)) + register.Count(w => w.HasOverdueDisposition(now));

        // Nothing waiting on a human: the tile disappears rather than reading zero.
        if (pending == 0 && awaiting == 0)
            return null;

        var secondary = pending > 0 && awaiting > 0
            ? string.Create(CultureInfo.CurrentCulture, $"{awaiting:N0} awaiting a disposition") : null;
        if (overdue > 0)
            secondary = secondary is null ? "Overdue" : $"{secondary} (overdue work)";
        return new AdminTileValue((pending > 0 ? pending : awaiting).ToString("N0", CultureInfo.CurrentCulture),
            Detail: pending > 0 ? "pending registration" : "awaiting a disposition",
            Severity: overdue > 0 ? TileSeverity.Warning : TileSeverity.Normal, Secondary: secondary);
    }

    IEnumerable<ChromeComponent> ISectionChrome.Components() =>
    [
        new(ChromeSlots.GovernanceDashboard, typeof(GovernanceWorkgroupsViewComponent), Weight: 20),
        new("community-groups", typeof(CommunityWorkgroupsViewComponent), Weight: 20),
    ];

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        yield return new RecurringJobDescriptor(
            WorkgroupRhythmJob.JobId, typeof(WorkgroupRhythmJob), "0 6 * * *",
            "Nudges coordinators of workgroups quiet for 30 days, and audits applications waiting 14 days. Never changes a workgroup itself.");
    }

    IEnumerable<ChromeComponent> ISectionMemberDashboard.Components() =>
        [new ChromeComponent(ChromeSlots.MemberDashboard, typeof(MyWorkgroupsViewComponent), Weight: 35)];

    async ValueTask<IEnumerable<ThingsToDoEntry>> ISectionThingsToDo.EntriesAsync(
        IServiceProvider services, CancellationToken ct)
    {
        if (services.GetRequiredService<ICurrentUserContext>().UserId is not { } userId)
            return [];

        var viewer = await services.GetRequiredService<IUserService>().GetUserInfoAsync(userId, ct);
        if (viewer is null) return [];

        var now = services.GetRequiredService<IClock>().GetCurrentInstant();
        var mine = await services.GetRequiredService<IWorkgroupService>().GetForMemberAsync(viewer.Id, ct);
        var coordinated = mine.Where(w => w.CoordinatorUserIds().Contains(viewer.Id)).ToList();
        if (coordinated.Count == 0)
            return [];

        var localizer = services.GetRequiredService<IStringLocalizer<WorkgroupsResource>>();
        var entries = new List<ThingsToDoEntry>();

        foreach (var workgroup in coordinated.Where(w => w.PendingMembers().Any()))
        {
            entries.Add(new ThingsToDoEntry($"workgroup-requests-{workgroup.Id}",
                localizer["Workgroups_Todo_MembershipRequests_Title"].Value,
                "fa-solid fa-user-plus",
                RawHref: $"/Workgroups/{workgroup.Slug}", Weight: 40)
            {
                Description = localizer["Workgroups_Todo_MembershipRequests_Description", workgroup.Name, workgroup.PendingMembers().Count()],
                ActionText = localizer["Workgroups_Todo_MembershipRequests_Action"].Value,
            });
        }

        foreach (var workgroup in coordinated.Where(w => w.IsUpdateDue(now)))
        {
            entries.Add(new ThingsToDoEntry($"workgroup-update-{workgroup.Id}",
                localizer["Workgroups_Todo_UpdateDue_Title"].Value,
                "fa-solid fa-people-group",
                RawHref: $"/Workgroups/{workgroup.Slug}", Weight: 45)
            {
                Description = localizer["Workgroups_Todo_UpdateDue_Description", workgroup.Name],
                ActionText = localizer["Workgroups_Todo_UpdateDue_Action"].Value,
            });
        }

        return entries;
    }
}
