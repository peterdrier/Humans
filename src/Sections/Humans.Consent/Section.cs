using Humans.Base;
using Humans.Base.Authorization;
using Humans.Base.Models.Tables;
using Humans.Consent.Models;
using Humans.Base.Constants;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Base.Interfaces.Caching;
using Humans.Base.Models;
using Humans.Consent.Contracts;
using Humans.Consent.Data;
using Humans.Consent.Health;
using Humans.Consent.Jobs;
using Humans.Consent.Services;
using Humans.Consent.ViewComponents;
using Humans.Email.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Issues.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Humans.Notifications.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Humans.Audit.Contracts;
using Microsoft.Extensions.Localization;
using Humans.Users.Contracts;
using static Humans.Base.Models.AccessLevel;
using static Humans.Base.Models.AccessMatrixFeature;
using Humans.Consent.Controllers;

[assembly: Humans.Base.Demo.NoDemoStory("No demo story written yet.")]

namespace Humans.Consent;

public sealed class Section :
    SectionBase,
    IIssueQueueOwner,
    ISectionRoles,
    ISectionAccessMatrix,
    ISectionAdminNav,
    ISectionHelp,
    ISectionJobs,
    ISectionHealthChecks,
    ISectionPolicies,
    IUserPart,
    ISectionChrome,
    ISectionMemberDashboard,
    ISectionThingsToDo
{
    void ISectionHealthChecks.AddHealthChecks(IHealthChecksBuilder builder, IConfiguration configuration)
    {
        builder.AddCheck<GitHubHealthCheck>("github", tags: [HealthCheckTags.External]);
    }

    IReadOnlyList<RoleDefinition> ISectionRoles.Roles { get; } =
    [
        new(ConsentRoles.ConsentAdmin, "Consent Admin",
            "Guardians of trust and safety. They review every new human's consent journey, ensuring our community standards are understood and upheld from day one.",
            "fa-solid fa-shield-heart",
            FormerNames: ["ConsentCoordinator"]),
    ];

    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [ConsentCheckStatus.Pending] = "bg-warning text-dark",
            [ConsentCheckStatus.Cleared] = "bg-success",
            [ConsentCheckStatus.Flagged] = "bg-danger",

            [MemberConsentFlag.Consented] = "bg-success",
            [MemberConsentFlag.ActionRequired] = "bg-warning text-dark",
            [SigningProgress.Complete] = "bg-success",
            [SigningProgress.Pending] = "bg-warning text-dark",
            [SigningProgress.Incomplete] = "bg-secondary",
            [LegalDocumentFlag.Required] = "bg-warning text-dark",
            [LegalDocumentFlag.Optional] = "bg-secondary",
            [LegalDocumentFlag.ReConsent] = "bg-warning text-dark",
            [LegalDocumentFlag.Active] = "bg-success",
            [LegalDocumentFlag.Archived] = "bg-secondary",
        });

        services.AddSingleton<IAuditActionContributor, ConsentAuditActions>();
        services.AddSingleton<INotificationSourceContributor, ConsentNotificationSources>();
        services.AddScoped<INotificationMeterContributor, ConsentNotificationMeters>();
        services.AddSectionDbContext<LegalDbContext>(sentinelTable: "legal_documents");

        services.AddSingleton<ILegalDocumentRepository, LegalDocumentRepository>();
        services.AddScoped<ConsentCaller>();
        services.AddScoped<IGitHubLegalDocumentConnector, GitHubLegalDocumentConnector>();

        // LegalDocumentSyncService is the sole writer and serves IAdminLegalDocumentService from the same keyed
        // inner instance, so admin and sync writes share one service.
        services.AddKeyedScoped<ILegalDocumentSyncManagement, LegalDocumentSyncService>(
            CachingLegalDocumentSyncService.InnerServiceKey);
        services.AddScoped<IAdminLegalDocumentService>(sp =>
            (LegalDocumentSyncService)sp.GetRequiredKeyedService<ILegalDocumentSyncManagement>(
                CachingLegalDocumentSyncService.InnerServiceKey));
        services.AddSingleton<CachingLegalDocumentSyncService>();
        services.AddSingleton<ILegalDocumentSyncManagement>(sp =>
            sp.GetRequiredService<CachingLegalDocumentSyncService>());
        services.AddSingleton<ICacheStats>(sp =>
            sp.GetRequiredService<CachingLegalDocumentSyncService>());

        services.AddHostedService(sp => sp.GetRequiredService<CachingLegalDocumentSyncService>());

        services.AddScoped<ILegalDocumentService, LegalDocumentService>();

        services.AddScoped<ILegalDocumentSyncRunner, LegalDocumentSyncRunner>();

        services.AddSingleton<IConsentRepository, ConsentRepository>();

        // The unkeyed concrete forwards to the keyed inner so IUserDataContributor reaches the undecorated service.
        services.AddKeyedScoped<IConsentManagement, ConsentService>(
            CachingConsentService.InnerServiceKey);
        services.AddScoped<ConsentService>(sp =>
            (ConsentService)sp.GetRequiredKeyedService<IConsentManagement>(
                CachingConsentService.InnerServiceKey));
        services.AddScoped<IUserDataContributor>(sp =>
            sp.GetRequiredService<ConsentService>());

        services.AddSingleton<CachingConsentService>();
        services.AddSingleton<IConsentManagement>(sp =>
            sp.GetRequiredService<CachingConsentService>());
        services.AddSingleton<IConsentService>(sp =>
            sp.GetRequiredService<CachingConsentService>());
        services.AddSingleton<IConsentSubmission>(sp =>
            sp.GetRequiredService<CachingConsentService>());
        services.AddSingleton<ICacheStats>(sp =>
            sp.GetRequiredService<CachingConsentService>());

        services.AddHostedService(sp => sp.GetRequiredService<CachingConsentService>());

        services.AddSingleton<IConsentReviewRepository, ConsentReviewRepository>();
        services.AddScoped<ConsentReviewService>();
        services.AddScoped<IConsentWrite>(sp => sp.GetRequiredService<ConsentReviewService>());
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<ConsentReviewService>());
        services.AddScoped<IConsentReviewQueueService, ConsentReviewQueueService>();

        services.AddSingleton<IConsentReminderRepository, ConsentReminderRepository>();
        services.AddScoped<ConsentReminderService>();
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<ConsentReminderService>());

        services.AddScoped<SyncLegalDocumentsJob>();
        services.AddScoped<SendReConsentReminderJob>();

        services.AddScoped<ConsentEmails>();
        services.AddScoped<IEmailPreviewContributor, ConsentEmailPreviews>();

        services.AddSingleton<ConsentMetricsService>();
        services.AddHostedService(sp => sp.GetRequiredService<ConsentMetricsService>());
    }

    // "Legal", not "Consent": stored issue rows still carry the section's old name.
    string IIssueQueueOwner.QueueKey => "Legal";

    string IIssueQueueOwner.AreaLabelResourceKey => "Issues_Area_Legal";

    IReadOnlyList<string> IIssueQueueOwner.PathSegments => ["legal", "consent"];

    IReadOnlyList<string> IIssueQueueOwner.OwningRoles => [ConsentRoles.ConsentAdmin];

    IReadOnlyList<AccessMatrixData> ISectionAccessMatrix.AccessMatrices =>
    [
        new()
        {
            Key = "ConsentReview",
            SectionName = "Consent Review",
            Order = 50,
            Roles = ["ConsentAdmin", "Board"],
            Features =
            [
                Of("View review queue", ("ConsentAdmin", Allowed), ("Board", Allowed)),
                Of("Clear consent checks", ("ConsentAdmin", Allowed), ("Board", Allowed)),
                Of("Flag / reject signup", ("ConsentAdmin", Allowed), ("Board", Allowed)),
                Of("Board voting", ("ConsentAdmin", Denied), ("Board", Allowed)),
            ],
        },
        new()
        {
            Key = "LegalDocuments",
            SectionName = "Legal Documents",
            Order = 92,
            Roles = ["Board", "Admin"],
            Features =
            [
                Of("Legal documents", ("Board", Allowed), ("Admin", Allowed)),
            ],
        },
    ];

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<ConsentReviewQueueController>("Review queue", nameof(ConsentReviewQueueController.Index), "fa-solid fa-clipboard-check", PolicyNames.ReviewQueueAccess,
                pillCount: ReviewQueuePillCountAsync),
            AdminLink<AdminLegalDocumentsController>("Legal documents", nameof(AdminLegalDocumentsController.LegalDocuments), "fa-solid fa-scale-balanced", PolicyNames.BoardOrAdmin),
        ]),
    ];

    private static async ValueTask<int?> ReviewQueuePillCountAsync(IServiceProvider sp)
    {
        var users = sp.GetRequiredService<IUserService>();
        var reviews = await sp.GetRequiredService<IConsentService>().GetConsentReviewsAsync();
        var count = (await users.GetAllUserInfosAsync()).Count(u =>
            (reviews.GetValueOrDefault(u.Id) ?? ConsentReviewInfo.None()).NeedsConsentReview(u));
        return count > 0 ? count : null;
    }

    IReadOnlyList<SectionHelpEntry> ISectionHelp.HelpEntries => HelpEntries;

    private static readonly IReadOnlyList<SectionHelpEntry> HelpEntries =
    [
        SectionHelpEntry.FromEmbeddedMarkdown(typeof(Section).Assembly, "ConsentReview", 70),
        SectionHelpEntry.FromEmbeddedMarkdown(typeof(Section).Assembly, "LegalDocuments", 83),
    ];

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        // 04:00 and 04:05, before Users' SuspendNonCompliantMembersJob at 04:30.
        yield return new RecurringJobDescriptor(
            "consent-reconsent-reminders", typeof(SendReConsentReminderJob), "5 4 * * *",
            "Emails members who still have to sign a new version of a required document.");

        yield return new RecurringJobDescriptor(
            "consent-legal-document-sync", typeof(SyncLegalDocumentsJob), "0 4 * * *",
            "Pulls the legal documents from GitHub, so a new version shows up in Humans.");
    }

    void ISectionPolicies.AddPolicies(AuthorizationOptions options)
    {
        options.AddPolicy(PolicyNames.ConsentAdminBoardOrAdmin, policy =>
            policy.RequireRole(ConsentRoles.ConsentAdmin, RoleNames.Board, RoleNames.Admin));

        options.AddPolicy(PolicyNames.ReviewQueueAccess, policy =>
            policy.RequireRole(ConsentRoles.ConsentAdmin, RoleNames.Board, RoleNames.Admin));
    }

    IEnumerable<UserPart> IUserPart.Parts() =>
    [
        new(UserPartSlots.AdminDetail, typeof(ConsentReviewCardViewComponent)),
        new(UserPartSlots.AccountStatus, typeof(RejectionReasonViewComponent)),
    ];

    IEnumerable<ChromeComponent> ISectionChrome.Components() =>
        [new(ChromeSlots.WidgetGallery, typeof(ConsentGalleryViewComponent))];

    IEnumerable<ChromeComponent> ISectionMemberDashboard.Components() =>
        [new(ChromeSlots.MemberDashboard, typeof(PendingConsentsAlertViewComponent), Weight: 5)];

    async ValueTask<IEnumerable<ThingsToDoEntry>> ISectionThingsToDo.EntriesAsync(
        IServiceProvider services, CancellationToken ct)
    {
        if (services.GetRequiredService<ICurrentUserContext>().UserId is not { } userId)
        {
            return [];
        }

        var progress = await services.GetRequiredService<IConsentService>()
            .GetConsentProgressAsync(userId, ct);
        if (progress.PendingCount == 0)
        {
            return [];
        }

        var localizer = services.GetRequiredService<IStringLocalizer<SharedResource>>();
        return
        [
            new ThingsToDoEntry("consents", localizer["Todo_Consents_Title"].Value,
                "fa-solid fa-file-signature", Controller: "Consent", Action: "Index", Weight: 20)
            {
                Description = localizer["Todo_Consents_Pending", progress.PendingCount, progress.RequiredCount],
                ActionText = localizer["Todo_Consents_Action"].Value,
            },
        ];
    }
}
