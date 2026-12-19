using Humans.Notifications.Contracts;
using Humans.Finance.Contracts;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Base.Models.Tables;
using Humans.Email.Contracts;
using Humans.Expenses.Authorization;
using Humans.Expenses.Contracts;
using Humans.Expenses.Data;
using Humans.Expenses.Jobs;
using Humans.Expenses.Models;
using Humans.Expenses.Services;
using Humans.Expenses.Services.Demo;
using Humans.Base.Demo;
using Humans.Gdpr.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Humans.Audit.Contracts;
using Humans.Permissions.Contracts;
using Humans.Teams.Contracts;
using Humans.Expenses.Controllers;
using Humans.Users.Contracts;

namespace Humans.Expenses;

public sealed class Section :
    SectionBase,
    ISectionAdminNav,
    ISectionJobs,
    ISectionPermissions
{
    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IAuditActionContributor, ExpensesAuditActions>();
        services.AddSectionDbContext<ExpensesDbContext>(sentinelTable: "expense_reports");

        services.AddSingleton<IExpenseRepository, ExpenseRepository>();
        services.AddScoped<ExpenseCaller>();
        services.AddScoped<ExpenseReportService>();
        services.AddScoped<INotificationMeterContributor>(sp => sp.GetRequiredService<ExpenseReportService>());
        services.AddScoped<IExpenseReportManagement>(sp => sp.GetRequiredService<ExpenseReportService>());
        services.AddScoped<IExpenseReportService>(sp => sp.GetRequiredService<ExpenseReportService>());
        services.AddScoped<ExpenseReviewService>();
        services.AddScoped<IExpenseReview>(sp => sp.GetRequiredService<ExpenseReviewService>());
        services.AddScoped<IExpenseReportBackgroundProcessor, ExpenseReportBackgroundProcessor>();
        // Takes nothing from Finance, so Finance can depend on it while ExpenseReportService depends on Finance.
        services.AddScoped<IExpenseHoldedBookingService, ExpenseHoldedBookingService>();
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<ExpenseReportService>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<ExpenseReportService>());


        services.AddScoped<ExpensesEmails>();
        services.AddScoped<IEmailPreviewContributor, ExpensesEmailPreviews>();

        services.AddScoped<IAuthorizationHandler, ExpenseReportAuthorizationHandler>();

        // Base cannot name ExpenseReportStatus, so the section registers its own badge colours.
        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [ExpenseReportStatus.Draft] = "bg-secondary",
            [ExpenseReportStatus.Submitted] = "bg-primary",
            [ExpenseReportStatus.CoordinatorEndorsed] = "bg-info text-dark",
            [ExpenseReportStatus.Approved] = "bg-success",
            [ExpenseReportStatus.Withdrawn] = "bg-secondary",
            [ExpenseHoldedSyncState.NotQueued] = "bg-secondary",
            [ExpenseHoldedSyncState.Queued] = "bg-secondary",
            [ExpenseHoldedSyncState.Retrying] = "bg-warning text-dark",
            [ExpenseHoldedSyncState.Failed] = "bg-danger",
            [ExpenseHoldedSyncState.Pushed] = "bg-success",
            [ExpenseHoldedSyncState.NotConfigured] = "bg-secondary",
            [LineFlag.Declined] = "bg-danger",
            [LineFlag.PartlyBooked] = "bg-warning text-dark",
            [ProofCoverage.Covered] = "bg-success",
            [ProofCoverage.Short] = "bg-warning text-dark",
            [ReceiptState.Attached] = "bg-success",
            [ReceiptState.Missing] = "bg-warning text-dark",
        });

        services.AddScoped<HoldedExpenseOutboxJob>();
        services.AddDemoStory<ExpensesDemoStory>(configuration);
    }

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            // The finance-admin door to the review queue, so it keeps the admin policy. Members reach the same page
            // from /Expenses.
            AdminLink<ExpensesController>("Review", nameof(ExpensesController.Review), "fa-solid fa-magnifying-glass-dollar", FinancePolicies.Manage),
        ]),
    ];


    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        yield return new RecurringJobDescriptor(
            "expenses-holded-outbox", typeof(HoldedExpenseOutboxJob), "*/5 * * * *",
            "Pushes approved expense reports to Holded as purchase documents.");
    }

    IReadOnlyList<Permission> ISectionPermissions.Permissions { get; } =
    [
        new(ExpensesPermissions.Manage, "Expenses_Permission_Endorse_Title", "Expenses_Permission_Endorse_Blurb",
            [TeamOwner.Kind], TopLevelOnly: false, AdminRoles: [FinanceRoles.FinanceAdmin], typeof(ExpensesResource)),
    ];
}
