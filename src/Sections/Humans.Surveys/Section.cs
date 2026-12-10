using System.Globalization;
using System.Security.Claims;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Base.Extensions;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Base.Models.Tables;
using Humans.Email.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Permissions.Contracts;
using Humans.Surveys.Authorization;
using Humans.Surveys.Contracts;
using Humans.Surveys.Data;
using Humans.Surveys.Jobs;
using Humans.Surveys.Services;
using Humans.Surveys.Services.WordingCheck;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Humans.Audit.Contracts;
using Humans.Surveys.Controllers;

[assembly: Humans.Base.Demo.NoDemoStory("No demo story written yet.")]

namespace Humans.Surveys;

public sealed class Section : SectionBase, ISectionRoles, ISectionAdminNav, ISectionPolicies, ISectionJobs,
    ISectionThingsToDo, ISectionPermissions
{
    IReadOnlyList<RoleDefinition> ISectionRoles.Roles { get; } =
    [
        new(SurveysRoles.SurveysAdmin, "Surveys Admin",
            "Survey stewards. They approve or reject submitted surveys, edit any survey, open and close them, send the invitations, and read every survey's results.",
            "fa-solid fa-square-poll-vertical"),
    ];

    IReadOnlyList<Permission> ISectionPermissions.Permissions { get; } =
    [
        new(SurveysPermissions.Run, "Surveys_Permission_Run_Title", "Surveys_Permission_Run_Blurb",
            [SurveysPermissions.WorkgroupKind], TopLevelOnly: false, AdminRoles: [SurveysRoles.SurveysAdmin],
            typeof(SurveysResource)),
        new(SurveysPermissions.Results, "Surveys_Permission_Results_Title", "Surveys_Permission_Results_Blurb",
            [SurveysPermissions.WorkgroupKind], TopLevelOnly: false, AdminRoles: [SurveysRoles.SurveysAdmin],
            typeof(SurveysResource)),
    ];

    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IAuditActionContributor, SurveysAuditActions>();

        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [SurveyStatus.Draft] = "bg-warning text-dark",
            [SurveyStatus.Open] = "bg-success",
            [SurveyStatus.Closed] = "bg-secondary",
            [SurveyStatus.PendingApproval] = "bg-info text-dark",
        });
        services.AddSectionDbContext<SurveysDbContext>(sentinelTable: "surveys");

        services.AddSingleton<ISurveyRepository, SurveyRepository>();   // IDbContextFactory ⇒ Singleton-safe
        services.AddScoped<SurveyService>();
        services.AddScoped<ISurveyService>(sp => sp.GetRequiredService<SurveyService>());
        services.AddScoped<SurveyAudience>();
        services.AddScoped<ISurveyWordingCheck, SurveyWordingCheck>();
        services.AddScoped<SurveyInvitationDelivery>();
        services.AddScoped<ISurveyInvitations>(sp => sp.GetRequiredService<SurveyInvitationDelivery>());
        services.AddScoped<ISurveyResponses, SurveyResponseService>();
        services.AddScoped<ISurveyResults, SurveyResultsService>();
        services.AddScoped<ISurveyAnalysisRead>(sp => sp.GetRequiredService<ISurveyResults>());
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<SurveyService>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<SurveyService>());
        services.AddScoped<ISurveyInviteTokenProvider, SurveyInviteTokenProvider>();
        services.AddScoped<SurveyPreviewTokenProvider>();
        services.AddScoped<ISurveyPreviewEmailService, SurveyPreviewEmailService>();

        services.AddScoped<SendSurveyReminderJob>();

        services.AddScoped<SurveysEmails>();
        services.AddScoped<IEmailPreviewContributor, SurveysEmailPreviews>();

        // Scoped: it asks the scoped permission service.
        services.AddScoped<SurveyAccess>();
        services.AddScoped<IAuthorizationHandler, SurveyAuthorizationHandler>();
    }

    void ISectionPolicies.AddPolicies(AuthorizationOptions options)
    {
        options.AddPolicy(SurveysPolicies.Read, policy =>
            policy.RequireRole(SurveysRoles.SurveysAdmin, RoleNames.Board, RoleNames.Admin));
        options.AddPolicy(SurveysPolicies.Manage, policy =>
            policy.RequireRole(SurveysRoles.SurveysAdmin, RoleNames.Admin));
    }

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            // App access, not Board: authoring is self-service and the index is scoped to what the viewer authored,
            // so a Board gate would leave authors with a page they may use and no way to reach it.
            AdminLink<SurveyAdminController>("Surveys", nameof(SurveyAdminController.Index), "fa-solid fa-square-poll-vertical", PolicyNames.AppAccess),
            AdminLink<SurveyAdminController>("Approvals", nameof(SurveyAdminController.Queue), "fa-solid fa-square-poll-vertical", SurveysPolicies.Read,
                pillCount: PillCounts.PendingApprovalQueueAsync)
        ])
    ];

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        yield return new RecurringJobDescriptor(
            "surveys-reminder", typeof(SendSurveyReminderJob), "0 9 * * *",
            "Sends the one 7-day reminder to survey invitees who haven't finished.");
    }

    async ValueTask<IEnumerable<ThingsToDoEntry>> ISectionThingsToDo.EntriesAsync(
        IServiceProvider services, ClaimsPrincipal user, CancellationToken ct)
    {
        if (user.GetUserId() is not { } userId)
        {
            return [];
        }

        var surveys = await services.GetRequiredService<ISurveyService>()
            .GetUnansweredAsync(userId, CultureInfo.CurrentUICulture.TwoLetterISOLanguageName, ct);
        var localizer = services.GetRequiredService<IStringLocalizer<SurveysResource>>();

        return surveys
            .Select(s => new ThingsToDoEntry(
                $"survey-{s.SurveyId}",
                localizer["Surveys_Todo_Title"].Value,
                "fa-solid fa-square-poll-vertical",
                RawHref: s.Link.InvitationToken is { } token
                    ? $"/Survey/Answer?t={Uri.EscapeDataString(token)}"
                    : $"/Survey/{Uri.EscapeDataString(s.Link.PublicSlug!)}",
                Weight: 30)
            {
                Description = localizer["Surveys_Todo_Pending", s.Title].Value,
                ActionText = localizer["Surveys_Todo_Action"].Value,
            })
            .ToList();
    }
}

internal static class PillCounts
{
    public static async ValueTask<int?> PendingApprovalQueueAsync(IServiceProvider sp)
    {
        var surveys = sp.GetRequiredService<ISurveyService>();
        var count = (await surveys.GetPendingApprovalQueueAsync(CancellationToken.None)).Count;
        return count > 0 ? count : null;
    }
}
