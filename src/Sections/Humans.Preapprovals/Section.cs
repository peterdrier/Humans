using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Base.Models.Tables;
using Humans.Preapprovals.Models;
using Humans.Email.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Preapprovals.Authorization;
using Humans.Preapprovals.Contracts;
using Humans.Preapprovals.Data;
using Humans.Preapprovals.Domain;
using Humans.Preapprovals.Jobs;
using Humans.Preapprovals.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Humans.Notifications.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Humans.Audit.Contracts;
using Humans.Preapprovals.Controllers;

[assembly: Humans.Base.Demo.NoDemoStory("No demo story written yet.")]

namespace Humans.Preapprovals;

public sealed class Section : SectionBase, ISectionAdminNav, ISectionJobs, ISectionPolicies
{
    public override string DisplayName => "Pre-Approvals";

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<PreapprovalsAdminController>("Programs", nameof(PreapprovalsAdminController.Index), "fa-solid fa-stamp", PreapprovalsPolicies.Manage),
        ]),
    ];

    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IAuditActionContributor, PreapprovalsAuditActions>();
        services.AddSingleton<INotificationSourceContributor, PreapprovalsNotificationSources>();
        services.AddSectionDbContext<PreapprovalsDbContext>(sentinelTable: "pre_programs");

        services.AddSingleton<IPreapprovalRepository, PreapprovalRepository>();

        services.AddScoped<PreapprovalNotices>(sp => new(
            sp.GetRequiredService<IUserService>(),
            sp.GetRequiredService<INotificationEmitter>(),
            sp.GetRequiredService<INotificationAutoResolve>(),
            sp.GetRequiredService<IEmailService>(),
            sp.GetRequiredService<PreapprovalsEmails>(),
            sp.GetRequiredService<ILogger<PreapprovalService>>()));
        services.AddScoped<PreapprovalDeadlineReminders>();
        services.AddScoped<PreapprovalService>();
        services.AddScoped<INotificationMeterContributor>(sp => sp.GetRequiredService<PreapprovalService>());
        services.AddScoped<IPreapprovalManagement>(sp => sp.GetRequiredService<PreapprovalService>());
        services.AddScoped<IPreapprovalService>(sp => sp.GetRequiredService<PreapprovalService>());
        services.AddScoped<IPreapprovalWrite>(sp => sp.GetRequiredService<PreapprovalService>());
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<PreapprovalService>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<PreapprovalService>());

        services.AddScoped<PreapprovalsCaller>();
        services.AddScoped<IAuthorizationHandler, PreapprovalsPolicyHandler>();
        services.AddScoped<IAuthorizationHandler, ProgramAuthorizationHandler>();

        services.AddScoped<PreapprovalRemindersJob>();

        services.AddScoped<PreapprovalsEmails>();
        services.AddScoped<IEmailPreviewContributor, PreapprovalsEmailPreviews>();

        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [ProgramIntake.Accepting] = "bg-success",
            [GrantStatus.Applied] = "bg-warning text-dark",
            [GrantStatus.Open] = "bg-primary",
            [GrantStatus.Claimed] = "bg-info text-dark",
            [GrantStatus.Consumed] = "bg-success",
            [GrantStatus.Declined] = "bg-secondary",
            [GrantStatus.Revoked] = "bg-danger",
            [ProgramStatus.Open] = "bg-success",
            [ProgramStatus.Closed] = "bg-secondary",
        });
    }

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        yield return new RecurringJobDescriptor(
            PreapprovalRemindersJob.JobId, typeof(PreapprovalRemindersJob), "5 5 * * *",
            "Reminds pre-approval holders 14 days and 3 days before their claim deadline.");
    }

    void ISectionPolicies.AddPolicies(AuthorizationOptions options)
    {
        options.AddPolicy(PreapprovalsPolicies.Manage, policy =>
            policy.AddRequirements(new ManagesPreapprovalsRequirement()));
        options.AddPolicy(PreapprovalsPolicies.Access, policy =>
            policy.AddRequirements(new PreapprovalsAccessRequirement()));
    }
}
