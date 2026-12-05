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
using NodaTime;

[assembly: Humans.Base.Demo.NoDemoStory("No demo story written yet.")]

namespace Humans.Issues;

/// <summary>
/// Issue reads, including per-viewer actionable counts, query the repository directly.
/// </summary>
public sealed class Section : SectionBase, ISectionAdminNav, ISectionChrome, ISectionJobs, ISectionDataMigrations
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

        services.AddScoped<IssuesService>();
        services.AddScoped<IIssuesService>(sp => sp.GetRequiredService<IssuesService>());
        services.AddMcpServer().WithTools<IssuesTool>();
        services.AddScoped<IIssueTriage>(sp => sp.GetRequiredService<IssuesService>());
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<IssuesService>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<IssuesService>());

        services.AddSingleton<IAuthorizationHandler, IssuesAuthorizationHandler>();

        services.AddScoped<CleanupIssuesJob>();
    }

    internal const string MergeMovesKey = "issues.move-merged-account-rows";

    IEnumerable<DataMigration> ISectionDataMigrations.Migrations() =>
    [
        new(MergeMovesKey, "Issues",
            "Move issues, assignments and comments left on merged-away accounts to the surviving account",
            "The merged-id lookups in Issues reads, which then find nothing left on a merged-away id",
            MergeMovesStatusAsync, ApplyMergeMovesAsync),
    ];

    private static async Task<DataMigrationStatus> MergeMovesStatusAsync(IServiceProvider sp, CancellationToken ct) =>
        new(["Merged-away account", "Surviving account", "References to move"],
            [.. (await sp.GetRequiredService<IssuesService>().PendingMergeMovesAsync(ct))
                .Select(p => (IReadOnlyList<string>)[p.From.ToString(), p.To.ToString(),
                    p.References.ToString(System.Globalization.CultureInfo.InvariantCulture)])]);

    private static async Task<int> ApplyMergeMovesAsync(IServiceProvider sp, Guid actorUserId, CancellationToken ct)
    {
        var issues = sp.GetRequiredService<IssuesService>();
        var now = sp.GetRequiredService<IClock>().GetCurrentInstant();
        var pending = await issues.PendingMergeMovesAsync(ct);
        foreach (var (from, to, _) in pending)
            await issues.ReassignAsync(from, to, actorUserId, now, ct);
        return pending.Sum(p => p.References);
    }

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<IssuesController>("Issues", nameof(IssuesController.Index), "fa-solid fa-bug", PolicyNames.AnyAdminRole, weight: 0)
        ])
    ];

    IEnumerable<ChromeComponent> ISectionChrome.Components() =>
        [new(ChromeSlots.UserMenu, typeof(IssuesUserMenuViewComponent))];

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        yield return new RecurringJobDescriptor(
            "issues-cleanup", typeof(CleanupIssuesJob), "0 5 * * *",
            "Deletes reported issues closed (resolved, won't fix or duplicate) more than 6 months ago, with their screenshots.");
    }
}
