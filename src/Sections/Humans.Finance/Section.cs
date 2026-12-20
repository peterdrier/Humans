using Humans.Base.Caching;
using Humans.Base.Configuration;
using Humans.Base.Constants;
using Humans.Base.Hosting;
using Humans.Base.Interfaces;
using Humans.Base.Interfaces.Caching;
using Humans.Base.Models.Tables;
using Humans.Email.Contracts;
using Humans.Finance.Contracts;
using Humans.Finance.Data;
using Humans.Finance.Jobs;
using Humans.Finance.Mcp;
using Humans.Finance.Models;
using Humans.Finance.Services;
using Humans.Finance.ViewComponents;
using Humans.Gdpr.Contracts;
using Humans.Settings.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Humans.Audit.Contracts;
using Humans.Finance.Controllers;

[assembly: Humans.Base.Demo.NoDemoStory("No demo story written yet.")]

namespace Humans.Finance;

public sealed class Section :
    SectionBase,
    ISectionRoles,
    ISectionAdminNav,
    ISectionConfiguration,
    ISectionJobs,
    ISectionPolicies,
    ISectionSettings,
    IUserPart
{
    IReadOnlyList<RoleDefinition> ISectionRoles.Roles { get; } =
    [
        new(FinanceRoles.FinanceAdmin, "Finance Admin",
            "Stewards of the purse. They manage budgets, track expenditures, and ensure every euro is accounted for with the transparency a nonprofit deserves.",
            "fa-solid fa-coins"),
    ];

    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [SupplierDocPayment.Paid] = "bg-success",
            [SupplierDocPayment.PartlyPaid] = "bg-warning text-dark",
            [SupplierDocPayment.Unpaid] = "bg-secondary",
            [SupplierDocPayment.Draft] = "bg-info text-dark",
            [SupplierDocPayment.Unknown] = "bg-secondary",
            [SupplierDocFlag.Quote] = "bg-warning text-dark",
            [SupplierDocFlag.PaidVsPending] = "bg-danger",
            [SupplierDocFlag.QuoteInGroup] = "bg-warning text-dark",
            [SupplierDocFlag.NamesDiffer] = "bg-secondary",
            [SepaTransferState.Generated] = "bg-secondary",
            [SepaTransferState.PartiallyBooked] = "bg-warning text-dark",
            [SepaTransferState.Booked] = "bg-success",
            [SepaTransferState.ReconcilePending] = "bg-warning text-dark",
            [SepaTransferState.Withdrawn] = "bg-secondary",
            [SepaFileState.Cancelled] = "bg-secondary",
            [SepaFileState.Done] = "bg-success",
            [CreditorPayoutState.InFlight] = "bg-warning text-dark",
            [CreditorIbanZone.OutsideEea] = "bg-warning text-dark",
            [FinanceTodoMark.Ties] = "bg-success",
            [FinanceTodoMark.Done] = "bg-success",
        });

        services.AddSingleton<IAuditActionContributor, FinanceAuditActions>();
        services.AddSectionDbContext<FinanceDbContext>(sentinelTable: "holded_category_map");

        // Absent the Sepa:* keys, /Finance/Creditors says payout is unavailable rather than generating a rejectable
        // file. The flat SEPA_CREDITOR_IBAN overrides the appsetting (not a fallback): this is the account the money
        // leaves, so the deployment-set value wins.
        services
            .Configure<SepaOptions>(configuration.GetSection("Sepa"))
            .Configure<SepaOptions>(opts =>
            {
                var flat = Environment.GetEnvironmentVariable("SEPA_CREDITOR_IBAN");
                if (!string.IsNullOrWhiteSpace(flat))
                    opts.CreditorIban = flat;
            });

        services.AddScoped<IFinanceRepository, Repository>();
        // Sweep failure counts must outlive scoped requests and jobs.
        services.AddSingleton(sp => new TrackedCache<string, Dictionary<string, int>>(
            "Finance.SepaStuckBankLines", warmOnStartup: false,
            sp.GetRequiredService<ILogger<Service>>()));
        services.AddSingleton<ICacheStats>(sp =>
            sp.GetRequiredService<TrackedCache<string, Dictionary<string, int>>>());
        services.AddScoped<FinanceCaller>();
        services.AddScoped<Service>();
        services.AddScoped<IFinanceService>(sp => sp.GetRequiredService<Service>());
        services.AddScoped<IFinanceWrite>(sp => sp.GetRequiredService<Service>());
        services.AddScoped<IFinanceAdminService>(sp => sp.GetRequiredService<Service>());
        services.AddScoped<SepaBankBookingJob>();
        services.AddScoped<ExpenseReconJob>();
        services.AddScoped<CreditorLinkCheckJob>();
        services.AddScoped<DailyDifferenceJob>();
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<Service>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<Service>());

        services.AddScoped<IPaymentDetailsRepository, PaymentDetailsRepository>();
        services.AddScoped<PaymentDetailsService>();
        services.AddScoped<IPaymentDetailsManagement>(sp => sp.GetRequiredService<PaymentDetailsService>());
        services.AddScoped<IUserDataContributor>(sp => sp.GetRequiredService<PaymentDetailsService>());
        services.AddScoped<IUserMerge>(sp => sp.GetRequiredService<PaymentDetailsService>());

        services.AddScoped<FinanceEmails>();
        services.AddScoped<IEmailPreviewContributor, FinanceEmailPreviews>();

        services.AddScoped<CashFlowService>();
        services.AddScoped<FinanceOverviewService>();
        services.AddScoped<FinanceTodoService>();
        services.AddScoped<PleoBooking>();
        // Both outlive a request: the run keeps going after the page is left, and its holds must span runs.
        services.AddSingleton<PleoBookingState>();
        services.AddSingleton<PleoBookingRunner>();
        services.AddSingleton<SepaBookingRunner>();

        services.AddMcpServer().WithTools<PleoEntriesTool>().WithTools<FinanceTool>();
    }

    IEnumerable<AdminNavGroup> ISectionAdminNav.Groups() =>
    [
        AdminGroup([
            AdminLink<FinanceController>("Overview", nameof(FinanceController.Index), "fa-solid fa-landmark", FinancePolicies.Read),
            AdminLink<FinanceController>("To do", nameof(FinanceController.ToDo), "fa-solid fa-list-check", FinancePolicies.Read),
            AdminLink<FinanceController>("Statements", nameof(FinanceController.Statements), "fa-solid fa-scale-balanced", FinancePolicies.Read),
            AdminLink<FinanceController>("Cash forecast", nameof(FinanceController.CashFlow), "fa-solid fa-chart-line", FinancePolicies.Read),
            AdminLink<FinanceController>("Creditors", nameof(FinanceController.Creditors), "fa-solid fa-users", FinancePolicies.Read),
            AdminLink<FinanceController>("SEPA payouts", nameof(FinanceController.Sepa), "fa-solid fa-money-bill-transfer", FinancePolicies.Read),
            AdminLink<FinanceController>("Pleo reconcile", nameof(FinanceController.Pleo), "fa-solid fa-credit-card", FinancePolicies.Read),
            AdminLink<FinanceController>("Expense recon", nameof(FinanceController.ExpenseRecon), "fa-solid fa-scale-balanced", FinancePolicies.Read),
            AdminLink<FinanceController>("Supplier recon", nameof(FinanceController.SupplierRecon), "fa-solid fa-file-invoice", FinancePolicies.Read),
            AdminLink<FinanceController>("Stripe recon", nameof(FinanceController.StripeRecon), "fa-brands fa-stripe-s", FinancePolicies.Read),
            AdminLink<FinanceController>("Account map", nameof(FinanceController.HoldedAccounts), "fa-solid fa-diagram-project", FinancePolicies.Read),
            AdminLink<FinanceController>("Unmatched docs", nameof(FinanceController.HoldedUnmatched), "fa-solid fa-question", FinancePolicies.Read),
        ]),
    ];

    void ISectionConfiguration.DeclareSettings(IConfiguration configuration, ConfigurationRegistry registry)
    {
        configuration.GetOptionalSetting(registry, "Sepa:CreditorName", "SEPA",
            importance: ConfigurationImportance.Recommended);
        configuration.GetOptionalSetting(registry, "Sepa:CreditorIban", "SEPA", isSensitive: true,
            importance: ConfigurationImportance.Recommended, setup: SepaCredentials.CreditorIban);
        configuration.GetOptionalSetting(registry, "Sepa:CreditorBic", "SEPA",
            importance: ConfigurationImportance.Recommended);
        configuration.GetOptionalSetting(registry, "Sepa:CreditorIdentifier", "SEPA",
            importance: ConfigurationImportance.Recommended);
        configuration.GetOptionalSetting(registry, "Sepa:ChargeBearer", "SEPA");
        // Defaults to €50 when unset.
        configuration.GetOptionalSetting(registry, "Sepa:MaxPayoutPerTransfer", "SEPA");
        // Either unset, /Finance/Sepa offers no Book buttons.
        configuration.GetOptionalSetting(registry, "Sepa:TreasuryAccountId", "SEPA",
            importance: ConfigurationImportance.Recommended);
        configuration.GetOptionalSetting(registry, "Sepa:TreasuryLedgerAccount", "SEPA",
            importance: ConfigurationImportance.Recommended);

        // Wins over the Sepa:CreditorIban appsetting.
        registry.RegisterEnvironmentVariable("SEPA_CREDITOR_IBAN", "SEPA", isSensitive: true,
            setup: SepaCredentials.CreditorIban);
    }

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        // The Sabadell line lands 6-50 h after a file is generated, so hourly buys nothing; :17 avoids the on-the-hour
        // stampede.
        yield return new RecurringJobDescriptor(
            "sepa-bank-booking", typeof(SepaBankBookingJob), "17 */2 * * *",
            "Books the SEPA transfers whose bank line has arrived from Sabadell, and retries reconciliations still pending.");

        // After Holded's nightly sync (03:00: purchase documents, then the ledger), so both mirrors it reads are fresh.
        yield return new RecurringJobDescriptor(
            "expense-recon", typeof(ExpenseReconJob), "30 3 * * *",
            "Recomputes the check of expense reports against Holded (shown at `/Finance/ExpenseRecon`) and logs its totals.");

        // After Holded's nightly sync, off the expense recon's minute.
        yield return new RecurringJobDescriptor(
            CreditorLinkCheckJob.JobId, typeof(CreditorLinkCheckJob), "45 3 * * *",
            "Checks every creditor binding against its Holded contact: flags a contact that is gone or carries another account on `/Finance/Creditors` (never rebinds), and carries a changed legal name or IBAN to Holded.");

        // After Holded's nightly sync, off the two jobs above.
        yield return new RecurringJobDescriptor(
            DailyDifferenceJob.JobId, typeof(DailyDifferenceJob), "50 3 * * *",
            "Stores the day's total difference between Holded and the cash accounts' sources, the chart on `/Finance/ToDo`, and logs it.");
    }

    void ISectionPolicies.AddPolicies(AuthorizationOptions options)
    {
        options.AddPolicy(FinancePolicies.Read, policy =>
            policy.RequireRole(FinanceRoles.FinanceAdmin, RoleNames.Board, RoleNames.Admin));

        options.AddPolicy(FinancePolicies.Manage, policy =>
            policy.RequireRole(FinanceRoles.FinanceAdmin, RoleNames.Admin));
    }

    IEnumerable<UserPart> IUserPart.Parts() =>
        [new(UserPartSlots.AdminDetailSidebar, typeof(PaymentDetailsViewComponent), Weight: 100)];

    IEnumerable<SettingsTab> ISectionSettings.Tabs() =>
    [
        new SettingsTab("finance", "Settings_TabFinance", typeof(FinanceSettingsTabViewComponent), FinancePolicies.Manage),
    ];
}
