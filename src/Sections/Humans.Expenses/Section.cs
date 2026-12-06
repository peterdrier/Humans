using Humans.Finance.Contracts;
using System.Globalization;
using Humans.Base.Authorization;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Base.Models.Tables;
using Humans.Email.Contracts;
using Humans.Expenses.Authorization;
using Humans.Expenses.Contracts;
using Humans.Expenses.Data;
using Humans.Expenses.Jobs;
using Humans.Expenses.Services;
using Humans.Expenses.Services.Dtos;
using Humans.Gdpr.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Humans.Audit.Contracts;
using Humans.Permissions.Contracts;
using Humans.Teams.Contracts;
using Humans.Expenses.Controllers;
using Humans.Users.Contracts;
using NodaTime;

[assembly: Humans.Base.Demo.NoDemoStory("No demo story written yet.")]

namespace Humans.Expenses;

public sealed class Section :
    SectionBase,
    ISectionAdminNav,
    ISectionAdminTiles,
    ISectionDataMigrations,
    ISectionJobs,
    ISectionPermissions,
    ISectionPolicies
{
    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IAuditActionContributor, ExpensesAuditActions>();
        services.AddSectionDbContext<ExpensesDbContext>(sentinelTable: "expense_reports");

        services.AddSingleton<IExpenseRepository, ExpenseRepository>();
        services.AddScoped<ExpenseReportService>();
        services.AddScoped<IExpenseReportManagement>(sp => sp.GetRequiredService<ExpenseReportService>());
        services.AddScoped<IExpenseReportService>(sp => sp.GetRequiredService<ExpenseReportService>());
        services.AddScoped<IExpenseReview, ExpenseReviewService>();
        services.AddScoped<IExpenseReportBackgroundProcessor, ExpenseReportBackgroundProcessor>();
        // Takes nothing from Finance, so Finance can depend on it while ExpenseReportService depends on Finance.
        services.AddScoped<IExpenseHoldedBookingService, ExpenseHoldedBookingService>();
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<ExpenseReportService>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<ExpenseReportService>());

        services.Configure<TravelReimbursementConfig>(configuration.GetSection("TravelReimbursement"));

        services.AddScoped<ExpensesEmails>();
        services.AddScoped<IEmailPreviewContributor, ExpensesEmailPreviews>();

        // Backdoor reaches it through PolicyNames.ExpenseReportView (ISectionPolicies on Section).
        services.AddScoped<IAuthorizationHandler, ExpenseReportAuthorizationHandler>();

        // Base cannot name ExpenseReportStatus, so the section registers its own badge colours.
        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [ExpenseReportStatus.Draft] = "bg-secondary",
            [ExpenseReportStatus.Submitted] = "bg-primary",
            [ExpenseReportStatus.CoordinatorEndorsed] = "bg-info text-dark",
            [ExpenseReportStatus.Approved] = "bg-success",
            [ExpenseReportStatus.Withdrawn] = "bg-secondary",
        });

        services.AddScoped<HoldedExpenseOutboxJob>();
    }

    internal const string MergeMovesKey = "expenses.move-merged-account-reports";

    IEnumerable<DataMigration> ISectionDataMigrations.Migrations() =>
    [
        new(MergeMovesKey, "Expenses",
            "Move expense reports left on merged-away accounts to the surviving account",
            "The merged-id lookups in Expenses reads, which then find no report on a merged-away id",
            MergeMovesStatusAsync, ApplyMergeMovesAsync),
    ];

    private static async Task<DataMigrationStatus> MergeMovesStatusAsync(IServiceProvider sp, CancellationToken ct) =>
        new(["Merged-away account", "Surviving account", "Reports to move"],
            [.. (await sp.GetRequiredService<ExpenseReportService>().PendingMergeMovesAsync(ct))
                .Select(p => (IReadOnlyList<string>)[p.From.ToString(), p.To.ToString(),
                    p.Reports.ToString(CultureInfo.InvariantCulture)])]);

    private static async Task<int> ApplyMergeMovesAsync(IServiceProvider sp, Guid actorUserId, CancellationToken ct)
    {
        var reports = sp.GetRequiredService<ExpenseReportService>();
        var now = sp.GetRequiredService<IClock>().GetCurrentInstant();
        var pending = await reports.PendingMergeMovesAsync(ct);
        foreach (var (from, to, _) in pending)
            await reports.ReassignAsync(from, to, actorUserId, now, ct);
        return pending.Sum(p => p.Reports);
    }

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            // The finance-admin door to the review queue, so it keeps the admin policy. Members reach the same page
            // from /Expenses.
            AdminLink<ExpensesController>("Review", nameof(ExpensesController.Review), "fa-solid fa-magnifying-glass-dollar", FinancePolicies.Manage)
        ])
    ];

    IEnumerable<AdminTile> ISectionAdminTiles.Tiles() =>
    [
        new AdminTile("expenses.reports", "Expense reports", "fa-solid fa-receipt", ReportsAsync,
            Policy: FinancePolicies.Read, Weight: 130)
    ];

    private static async ValueTask<AdminTileValue?> ReportsAsync(IServiceProvider sp, CancellationToken ct)
    {
        var reports = await sp.GetRequiredService<IExpenseReportManagement>().GetAllAsync(ct);
        return new AdminTileValue(
            reports.Count.ToString("N0", CultureInfo.CurrentCulture),
            Detail: string.Create(CultureInfo.CurrentCulture, $"€{reports.Sum(r => r.Total):N0} total, all statuses"));
    }

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        yield return new RecurringJobDescriptor(
            "expenses-holded-outbox", typeof(HoldedExpenseOutboxJob), "*/5 * * * *",
            "Pushes approved expense reports to Holded as purchase documents.");
    }

    void ISectionPolicies.AddPolicies(AuthorizationOptions options)
    {
        // Registered here so Backdoor reaches the same View check ExpensesController uses without the requirement type
        // leaving this section.
        options.AddPolicy(PolicyNames.ExpenseReportView, policy =>
            policy.AddRequirements(new ExpenseReportOperationRequirement(ExpenseReportOperation.View)));
    }

    IReadOnlyList<Permission> ISectionPermissions.Permissions { get; } =
    [
        new(ExpensesPermissions.Endorse, "Expenses_Permission_Endorse_Title", "Expenses_Permission_Endorse_Blurb",
            [TeamOwner.Kind], TopLevelOnly: false, AdminRoles: [FinanceRoles.FinanceAdmin], typeof(ExpensesResource)),
    ];
}
