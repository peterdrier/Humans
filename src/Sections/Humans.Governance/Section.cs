using System.Security.Claims;
using Humans.Base;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Base.Hosting;
using Humans.Audit.Contracts;
using Humans.Calendar.Contracts;
using Humans.Base.Interfaces;
using Humans.Base.Interfaces.Caching;
using Humans.Base.Models;
using Humans.Base.Models.Tables;
using Humans.Email.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Google.Contracts;
using Humans.Governance.Contracts;
using Humans.Governance.Data;
using Humans.Governance.Domain;
using Humans.Governance.Jobs;
using Humans.Governance.Models;
using Humans.Governance.Services;
using Humans.Governance.Services.Contributors;
using Humans.Governance.Services.Demo;
using Humans.Base.Demo;
using Humans.Governance.Services.Dtos;
using Humans.Governance.ViewComponents;
using Humans.Issues.Contracts;
using Humans.Users.Contracts;
using Microsoft.Extensions.Configuration;
using Humans.Notifications.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using static Humans.Base.Models.AccessLevel;
using static Humans.Base.Models.AccessMatrixFeature;
using Humans.Governance.Controllers;

namespace Humans.Governance;

/// <summary>
/// Governance's DI entry point. No caching decorator: at a handful of Board-driven writes a
/// week the service reads through the repository per request and invalidates the nav /
/// notification-meter / voting-badge caches inline after a write.
/// </summary>
public sealed class Section :
    SectionBase,
    IIssueQueueOwner,
    ISectionAccessMatrix,
    ISectionAdminNav,
    ISectionChrome,
    ISectionHandovers,
    ISectionHelp,
    ISectionJobs,
    ISectionMemberDashboard,
    ISectionThingsToDo,
    IUserPart
{
    IEnumerable<UserPart> IUserPart.Parts() =>
        [new(UserPartSlots.NameBadge, typeof(MembershipTierBadgeViewComponent))];

    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IAuditActionContributor, GovernanceAuditActions>();
        services.AddSingleton<INotificationSourceContributor, GovernanceNotificationSources>();
        services.AddScoped<INotificationMeterContributor, GovernanceNotificationMeters>();
        services.AddSectionDbContext<GovernanceDbContext>(sentinelTable: "applications");

        services.AddSingleton<IApplicationRepository, ApplicationRepository>();

        services.AddSingleton<IMembershipTierRepository>(sp => (IMembershipTierRepository)sp.GetRequiredService<IApplicationRepository>());
        services.AddScoped<MembershipTierService>();
        services.AddKeyedScoped<IGovernanceService>(CachingGovernanceService.InnerServiceKey,
            (sp, _) => sp.GetRequiredService<MembershipTierService>());
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<MembershipTierService>());
        // Snapshot legacy tier grants before ApplicationDecisionService moves their applications.
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<MembershipTierService>());
        services.AddSingleton<CachingGovernanceService>();
        services.AddSingleton<IGovernanceService>(sp => sp.GetRequiredService<CachingGovernanceService>());
        services.AddSingleton<ICacheStats>(sp => sp.GetRequiredService<CachingGovernanceService>());

        services.AddScoped<ApplicationDecisionService>();
        services.AddKeyedScoped<IGovernanceManagement>(CachingGovernanceManagement.InnerServiceKey,
            (sp, _) => sp.GetRequiredService<ApplicationDecisionService>());
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<ApplicationDecisionService>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<ApplicationDecisionService>());
        services.AddSingleton<CachingGovernanceManagement>();
        services.AddSingleton<IGovernanceManagement>(sp => sp.GetRequiredService<CachingGovernanceManagement>());
        services.AddSingleton<ICacheStats>(sp => sp.GetRequiredService<CachingGovernanceManagement>());

        services.AddScoped<IGovernanceIndexService, GovernanceIndexService>();

        services.AddSingleton<IGovernanceBodyRepository, GovernanceBodyRepository>();
        services.AddScoped<GovernanceBodyLinksService>();
        services.AddScoped<GovernanceBodyRosters>();
        services.AddScoped<GovernanceBodySync>();
        services.AddScoped<GovernanceBodyGoogleSource>();
        services.AddScoped<IGoogleGroupMembershipSource>(sp => sp.GetRequiredService<GovernanceBodyGoogleSource>());
        services.AddScoped<IGoogleDriveAccessSource>(sp => sp.GetRequiredService<GovernanceBodyGoogleSource>());
        services.AddScoped<GovernanceBoardSeats>();
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<GovernanceBoardSeats>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<GovernanceBoardSeats>());

        // Assembly votes. The service is the embargo boundary, so nothing here exposes the
        // repository outside the section and no caching decorator wraps it — a cached tally
        // is a leaked tally.
        services.AddSingleton<IAssemblyVoteRepository, AssemblyVoteRepository>();
        services.AddScoped<AssemblyVoteService>();
        services.AddScoped<IAssemblyVoteService>(sp => sp.GetRequiredService<AssemblyVoteService>());
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<AssemblyVoteService>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<AssemblyVoteService>());
        services.AddDemoStory<GovernanceDemoStory>(configuration);
        // Singleton: the cache of linked pull requests outlives a request.
        services.AddSingleton<GitHubPullRequestSource>();
        services.AddSingleton<ICacheStats>(sp => sp.GetRequiredService<GitHubPullRequestSource>());
        services.AddScoped<ICalendarFeedContributor, GeneralAssemblyCalendarContributor>();
        services.AddScoped<AssemblyVoteLapseJob>();


        // Base cannot name a moved section's enums, so the section pushes its badge rows into
        // the Humans.UI registry rather than Humans.UI referencing this section.
        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [ApplicationStatus.Submitted] = "bg-primary",
            [ApplicationStatus.Approved] = "bg-success",
            [ApplicationStatus.Rejected] = "bg-danger",
            [ApplicationStatus.Withdrawn] = "bg-secondary",

            [VoteChoice.Yay] = "bg-success",
            [VoteChoice.Maybe] = "bg-warning text-dark",
            [VoteChoice.No] = "bg-danger",
            [VoteChoice.Abstain] = "bg-secondary",

            [AssemblyVoteStatus.Draft] = "bg-secondary",
            [AssemblyVoteStatus.Open] = "bg-primary",
            [AssemblyVoteStatus.Closed] = "bg-success",
            [AssemblyVoteStatus.Cancelled] = "bg-danger",

            [AssemblyFlag.NotAnnounced] = "bg-warning text-dark",
            [AssemblyFlag.VotingOpen] = "bg-warning text-dark",
            [AssemblyFlag.ResultsIn] = "bg-success",
            [BallotFlag.Voted] = "bg-success",
            [BallotFlag.NotVoted] = "bg-warning text-dark",

            [AssemblyItemOutcome.None] = "bg-secondary",
            [AssemblyItemOutcome.Passed] = "bg-success",
            [AssemblyItemOutcome.NotPassed] = "bg-danger",
            [AssemblyItemOutcome.Tied] = "bg-warning text-dark",
            [AssemblyItemOutcome.Elected] = "bg-success",
            [AssemblyItemOutcome.NobodyElected] = "bg-secondary",
            [AssemblyItemOutcome.Cancelled] = "bg-danger",

            [AssemblyVoteVerdict.Passed] = "bg-success",
            [AssemblyVoteVerdict.Failed] = "bg-danger",
            [AssemblyVoteVerdict.Tie] = "bg-warning text-dark",

            [AssemblyBallotChoice.Yes] = "bg-success",
            [AssemblyBallotChoice.No] = "bg-danger",
            [AssemblyBallotChoice.Abstain] = "bg-secondary",
            [AssemblyBallotChoice.Ranked] = "bg-primary",
        });

        services.AddScoped<GovernanceEmails>();
        services.AddScoped<IEmailPreviewContributor, GovernanceEmailPreviews>();

        services.AddScoped<TermRenewalReminderJob>();
        services.AddScoped<MembershipTierExpiryJob>();

        services.AddSingleton<GovernanceMetricsService>();
        services.AddHostedService(sp => sp.GetRequiredService<GovernanceMetricsService>());
    }

    string IIssueQueueOwner.QueueKey => "Governance";

    string IIssueQueueOwner.AreaLabelResourceKey => "Issues_Area_Governance";

    IReadOnlyList<string> IIssueQueueOwner.PathSegments => ["board", "voting"];

    IReadOnlyList<string> IIssueQueueOwner.OwningRoles => [RoleNames.Board];

    IReadOnlyList<AccessMatrixData> ISectionAccessMatrix.AccessMatrices =>
    [
        new()
        {
            Key = "Governance",
            SectionName = "Governance",
            Order = 40,
            Roles = ["Volunteer", "Board"],
            Features =
            [
                Of("View estatutos", ("Volunteer", Allowed), ("Board", Allowed)),
                Of("Apply for tier", ("Volunteer", Allowed), ("Board", Allowed)),
                Of("View applications", ("Volunteer", Limited), ("Board", Allowed)),
                Of("Vote on applications", ("Volunteer", Denied), ("Board", Allowed)),
            ],
        },
    ];

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<GovernanceBoardVotingController>("Voting", nameof(GovernanceBoardVotingController.BoardVoting), "fa-solid fa-check-to-slot", PolicyNames.BoardOrAdmin,
                 pillCount: PillCounts.VotingQueueAsync),
            AdminLink<GovernanceApplicationsController>("Applications", nameof(GovernanceApplicationsController.Admin), "fa-solid fa-file-signature", PolicyNames.BoardOrAdmin),
            AdminLink<GovernanceAssemblyAdminController>("General Assemblies", nameof(GovernanceAssemblyAdminController.Index), "fa-solid fa-people-group", PolicyNames.BoardOrAdmin),
        ]),
    ];

    IEnumerable<ChromeComponent> ISectionChrome.Components() =>
        [new(ChromeSlots.WidgetGallery, typeof(GovernanceGalleryViewComponent))];

    IEnumerable<Handover> ISectionHandovers.Handovers() => [GovernanceBodyLinksHandover.FromTeams];

    IReadOnlyList<SectionHelpEntry> ISectionHelp.HelpEntries => Entries;

    // Read once per process: the markdown ships inside this assembly and never changes at runtime.
    private static readonly IReadOnlyList<SectionHelpEntry> Entries =
    [
        SectionHelpEntry.FromEmbeddedMarkdown(typeof(Section).Assembly, "Governance", 60),
    ];

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        // 90-day horizon.
        yield return new RecurringJobDescriptor(
            "governance-term-renewal-reminder", typeof(TermRenewalReminderJob), "15 5 * * 1",
            "Reminds Colaboradores and Asociados whose term ends within 90 days to apply for renewal.");

        // Tier term expiry. Five minutes after the hourly system-team sync's midnight run, which has
        // already dropped the lapsed members from their team; the sync reads the dated
        // approvals, so it never waits on this.
        yield return new RecurringJobDescriptor(
            "governance-membership-tier-expiry", typeof(MembershipTierExpiryJob), "5 0 * * *",
            "Moves members whose Colaborador or Asociado term has ended down a tier, with an audit entry for each.");

        // Close lapsed assembly votes and send the T-24h ballot reminders. Hourly is enough:
        // the service closes a lapsed vote inline on any request that sees the deadline, so
        // this only has to catch votes nobody looked at.
        yield return new RecurringJobDescriptor(
            "governance-assembly-vote-lapse", typeof(AssemblyVoteLapseJob), "0 * * * *",
            "Closes assembly votes past their deadline. Reminds those who haven't voted 24 hours before a vote's deadline, or before a General Assembly starts.");
    }

    IEnumerable<ChromeComponent> ISectionMemberDashboard.Components() =>
    [
        new ChromeComponent(ChromeSlots.MemberDashboard, typeof(MemberTermStatusViewComponent), Weight: 10),
        new ChromeComponent(ChromeSlots.MemberDashboard, typeof(AssemblyVotesCardViewComponent), Weight: 15),
        new ChromeComponent(ChromeSlots.MemberDashboard, typeof(GovernanceApplicationsTileViewComponent), Weight: 40),
    ];

    async ValueTask<IEnumerable<ThingsToDoEntry>> ISectionThingsToDo.EntriesAsync(
        IServiceProvider services, CancellationToken ct)
    {
        if (services.GetRequiredService<ICurrentUserContext>().UserId is not { } userId)
        {
            return [];
        }

        var localizer = services.GetRequiredService<IStringLocalizer<SharedResource>>();
        return await VoteEntriesAsync(services, userId, localizer, ct);
    }

    /// <summary>
    /// One entry per open vote the member may cast in, until they have a ballot on
    /// record. Non-roster members get nothing here: they can see the vote, but there is
    /// nothing for them to do. Assembly items are left out: the home page's assembly card
    /// carries them, with its "Vote now" button into the voting flow.
    /// </summary>
    private static async ValueTask<IEnumerable<ThingsToDoEntry>> VoteEntriesAsync(
        IServiceProvider services, Guid userId, IStringLocalizer<SharedResource> localizer, CancellationToken ct)
    {
        var votes = await services.GetRequiredService<IAssemblyVoteService>()
            .GetVotesForMemberAsync(userId, ct);

        return [.. votes
            .Where(v => v.Status == AssemblyVoteStatus.Open && v.IsOnRoster && !v.HasBallot && v.GeneralAssemblyId is null)
            .OrderByDescending(v => v.ClosesAt)
            .Select(v => new ThingsToDoEntry(
                $"assembly-vote-{v.Id}",
                localizer["Todo_AssemblyVote_Title"].Value,
                "fa-solid fa-check-to-slot",
                Controller: "GovernanceVotes", Action: "Index", Weight: 15)
            {
                Description = localizer["Todo_AssemblyVote_Pending", v.Title],
                ActionText = localizer["Todo_AssemblyVote_Action"].Value,
            })];
    }
}

internal static class PillCounts
{
    public static async ValueTask<int?> VotingQueueAsync(IServiceProvider sp)
    {
        var http = sp.GetRequiredService<IHttpContextAccessor>();
        var idClaim = http.HttpContext?.User.FindFirst(ClaimTypes.NameIdentifier);
        if (idClaim is null || !Guid.TryParse(idClaim.Value, out var userId))
            return null;
        var applications = sp.GetRequiredService<IGovernanceManagement>();
        var count = await applications.GetUnvotedApplicationCountAsync(userId);
        return count > 0 ? count : null;
    }
}
