using System.Globalization;
using Humans.Base.Authorization;
using Humans.Base.Models.Tables;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Email.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Issues.Authorization;
using Humans.Issues.Contracts;
using Humans.Issues.Data;
using Humans.Issues.Domain;
using Humans.Issues.Jobs;
using Humans.Issues.Models;
using Humans.Issues.Services;
using Humans.Issues.ViewComponents;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Humans.Notifications.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Humans.Audit.Contracts;
using Humans.Issues.Controllers;
using Humans.Issues.Mcp;
using Humans.Users.Contracts;

[assembly: Humans.Base.Demo.NoDemoStory("No demo story written yet.")]

namespace Humans.Issues;

/// <summary>
/// Issue reads, including per-viewer actionable counts, query the repository directly.
/// </summary>
public sealed class Section : SectionBase, ISectionAdminNav, ISectionAdminTiles, ISectionChrome, ISectionJobs
{
    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [IssueStatus.Triage] = "bg-warning text-dark",
            [IssueStatus.Open] = "bg-primary text-white",
            [IssueStatus.InProgress] = "bg-info text-dark",
            [IssueStatus.Resolved] = "bg-success text-white",
            [IssueStatus.WontFix] = "bg-secondary text-white",
            [IssueStatus.Duplicate] = "bg-secondary text-white",
        });

        services.AddSingleton<IAuditActionContributor, IssuesAuditActions>();
        services.AddSingleton<INotificationSourceContributor, IssuesNotificationSources>();
        services.AddSectionDbContext<IssuesDbContext>(sentinelTable: "issues");

        services.AddSingleton<IIssuesRepository, IssuesRepository>();

        services.AddSingleton<IssueSectionRouting>();
        services.AddScoped<IssuesEmails>();
        services.AddScoped<IEmailPreviewContributor, IssuesEmailPreviews>();

        services.AddScoped<IssuesCaller>();
        services.AddScoped<IssuesService>();
        services.AddScoped<IIssuesService>(sp => sp.GetRequiredService<IssuesService>());
        services.AddMcpServer().WithTools<IssuesTool>();
        services.AddScoped<IIssueTriage>(sp => sp.GetRequiredService<IssuesService>());
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<IssuesService>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<IssuesService>());
        services.AddScoped<INotificationMeterContributor>(sp => sp.GetRequiredService<IssuesService>());

        services.AddScoped<IAuthorizationHandler, IssuesAuthorizationHandler>();

        services.AddScoped<CleanupIssuesJob>();
    }

    private static readonly AdminNavItem IssuesLink =
        AdminLink<IssuesController>("Issues", nameof(IssuesController.Index), "fa-solid fa-bug", PolicyNames.AnyAdminRole, weight: 0);

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() => [AdminGroup([IssuesLink])];

    IEnumerable<AdminTile> ISectionAdminTiles.Tiles() =>
    [
        new("issues.open", "Issues", OpenAsync, PolicyNames.AnyAdminRole, Weight: 40)
        {
            Tools = [IssuesLink with { Label = "Open issues", RouteValues = new { view = IssueViewMode.Open } }],
        },
    ];

    private static async ValueTask<AdminTileValue?> OpenAsync(IServiceProvider sp, CancellationToken ct)
    {
        // The Open view includes work in progress. The user-menu badge excludes it.
        var filter = new IssueListFilter(
            Statuses: [.. Enum.GetValues<IssueStatus>().Where(s => !s.IsTerminal())],
            Limit: int.MaxValue);
        var open = await sp.GetRequiredService<IIssuesService>().GetIssueListAsync(filter, ct);
        return new AdminTileValue(open.Count.ToString("N0", CultureInfo.CurrentCulture), Detail: "open");
    }

    IEnumerable<ChromeComponent> ISectionChrome.Components() =>
        [new(ChromeSlots.UserMenu, typeof(IssuesUserMenuViewComponent))];

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        yield return new RecurringJobDescriptor(
            "issues-cleanup", typeof(CleanupIssuesJob), "0 5 * * *",
            "Deletes reported issues closed (resolved, won't fix or duplicate) more than 6 months ago, with their screenshots.");
    }
}
