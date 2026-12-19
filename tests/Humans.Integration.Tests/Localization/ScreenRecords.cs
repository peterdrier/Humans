using System.Globalization;
using Humans.Budget.Contracts;
using Humans.Consent.Services;
using Humans.Finance.Contracts;
using Humans.Google.Contracts;
using Humans.Holded.Contracts;
using Humans.Holded.Services;
using Humans.Integration.Tests.Infrastructure;
using Humans.Store.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NodaTime;
using NSubstitute;

namespace Humans.Integration.Tests.Localization;

/// <summary>Draft and detail pages. The finance import reads a two-line in-memory provider, never an API.</summary>
internal sealed record ScreenRecords(
    Guid BudgetYear, Guid BudgetCategory, Guid Grant, Guid Campaign, Guid Program, Guid Expense, Guid Line,
    Guid Product, Guid Order, Guid Application, Guid Document, Guid Issue, Guid GroupResource)
{
    internal const string GroupAddress = "screen-helpers@example.invalid";
    internal const int Supplies = 62900177;
    internal const int Creditor = 41000177;
    internal const int Entry = 177;
    internal const int Sales = 70000177;
    internal const string Invoice = "screen-invoice";

    public static void Configure(IServiceCollection services)
    {
        services.RemoveAll<IHoldedClient>();
        services.AddSingleton(sp =>
        {
            var now = sp.GetRequiredService<IClock>().GetCurrentInstant() - Duration.FromDays(1);
            var client = Substitute.For<IHoldedClient>();
            HoldedAccountDto[] accounts =
            [
                new() { Id = "screen-supplies", Number = Supplies, Name = "Screen supplies", Debit = 5, Credit = 0, Balance = 5 },
                new() { Id = "screen-payable", Number = Creditor, Name = "Screen payable", Debit = 0, Credit = 5, Balance = -5 },
                new() { Id = "screen-sales", Number = Sales, Name = "Screen sales", Debit = 0, Credit = 0, Balance = 0 },
            ];
            HoldedLedgerLineDto[] lines =
            [
                new() { EntryNumber = Entry, Line = 1, Date = now, AccountNum = Supplies, Debit = 5, Credit = 0, Description = "Screen supplies" },
                new() { EntryNumber = Entry, Line = 2, Date = now, AccountNum = Creditor, Debit = 0, Credit = 5, Description = "Screen payable" },
            ];
            client.ListAccountingAccountsAsync(Arg.Any<CancellationToken>()).Returns(accounts);
            // A sales document is created, approved and rendered locally; ScreenStates supplies its totals.
            client.IsConfigured.Returns(true);
            client.FindSalesDocumentIdsByTagAsync(Arg.Any<HoldedSalesDocumentKind>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns([]);
            client.CreateSalesDocumentAsync(Arg.Any<HoldedSalesDocumentKind>(), Arg.Any<HoldedSalesDocumentInput>(), Arg.Any<CancellationToken>())
                .Returns(Invoice);
            client.GetSalesDocumentPdfAsync(Arg.Any<HoldedSalesDocumentKind>(), Invoice, Arg.Any<CancellationToken>())
                .Returns(ScreenFile.Pdf.Bytes);
            client.ListLedgerEntriesAsync(Arg.Any<LocalDate>(), Arg.Any<LocalDate>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
                .Returns(call => [.. lines.Where(line =>
                    call.ArgAt<int?>(2) is not { } account || line.AccountNum == account)]);
            return client;
        });
    }

    public static async Task<ScreenRecords> CreateAsync(
        HumansWebApplicationFactory factory, ScreenFixture f, ScreenForms admin, string day)
    {
        using var scope = factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        using var member = await ScreenForms.SignInAsync(factory, "volunteer");
        using var lead = await ScreenForms.SignInAsync(factory, "barrio-1-lead");
        await admin.PostAsync($"/Teams/{f.TeamId}/Edit", ("Id", f.TeamId.ToString()), ("Name", "Dev Test Department"),
            ("RequiresApproval", "true"), ("IsActive", "true"), ("EarlyEntryEnabled", "true"),
            ("GoogleGroupPrefix", "screen-helpers"));
        await admin.PostAsync($"/Google/Teams/{f.Team}/Resources/LinkGroup", ("GroupEmail", GroupAddress));
        var resource = (await sp.GetRequiredService<ITeamResourceService>().GetTeamResourcesAsync(f.TeamId))
            .Single(r => string.Equals(r.GoogleId, "screen-group", StringComparison.Ordinal));

        // An optional inactive document without a source has no sync or membership side effect.
        await admin.PostAsync("/Legal/Admin/Documents/Create",
            ("Name", "Screen agreement"), ("TeamId", f.TeamId.ToString()), ("GracePeriodDays", "7"),
            ("IsRequired", "false"), ("IsActive", "false"));
        var document = (await sp.GetRequiredService<IAdminLegalDocumentService>().GetLegalDocumentsAsync(f.TeamId))
            .Single(d => string.Equals(d.Name, "Screen agreement", StringComparison.Ordinal));
        var issue = await member.UploadAsync("/Issues", "Screenshot", ScreenFile.Png, ("Title", "Screen question"),
            ("Category", "Question"), ("Description", "Where is the synthetic tent?"));
        var application = await member.PostAsync("/Governance/Applications/Create", ("MembershipTier", "Colaborador"),
            ("Motivation", "I would like to help the volunteers welcome new community members to our event."),
            ("ConfirmAccuracy", "true"));
        var grant = await admin.PostAsync("/Grants/Admin/New", ("Name", "Screen entitlement"),
            ("Entitles", "Water bottle"), ("EventSettingsId", f.EventId.ToString()), ("IssuedBy", "Managers"),
            ("Status", "Open"), ("ManagerUserIds[0]", f.People["admin"].ToString()));
        // Draft only. No codes, audience, activation or dispatch.
        var campaign = await admin.PostAsync("/Campaigns/Admin/Create", ("Title", "Screen invitation"),
            ("EmailSubject", "Test invitation"), ("EmailBodyTemplate", "Example {{Code}}"));
        // The catalog checks a revenue account against the synced chart.
        if (!await sp.GetRequiredService<IHoldedService>().SyncLedgerAsync())
            throw new InvalidOperationException("The in-memory journal did not import.");
        await admin.PostAsync("/Store/Admin/Catalog/Save", ("Name", "Screen bottle"),
            ("EventSettingsId", f.EventId.ToString()), ("Description", "One bottle"), ("UnitPriceEur", "5"),
            ("VatRatePercent", "21"), ("OrderableUntil", day), ("IsActive", "true"),
            ("HoldedRevenueAccountNum", Sales.ToString(CultureInfo.InvariantCulture)));
        var current = await sp.GetRequiredService<StoreEvents>().CurrentAsync();
        var product = (await sp.GetRequiredService<CatalogService>().GetAllProductsForEventAsync(current)).Single();
        var order = await lead.PostAsync($"/Store/Order/Create/{f.SeasonId}");

        await admin.PostAsync("/Development/Seed/budget");
        var budget = await sp.GetRequiredService<IBudgetService>().GetActiveYearAsync()
            ?? throw new InvalidOperationException("No demo budget.");
        var category = budget.Groups.SelectMany(group => group.Categories).OrderBy(c => c.Name, StringComparer.Ordinal).First();
        await sp.GetRequiredService<IFinanceWrite>().CreateOrLinkExpenseAccountAsync("Screen supplies", Supplies);
        var account = Supplies.ToString(CultureInfo.InvariantCulture);
        var program = await admin.PostAsync("/Preapprovals/Admin/New", ("Name", "Screen support"),
            ("Kind", "FixedPerPerson"), ("PerPersonAmount", "50"), ("HoldedAccountNumber", account),
            ("AcceptsApplications", "true"), ("ClaimBy", day), ("Status", "Open"),
            ("ManagerUserIds[0]", f.People["admin"].ToString()));
        var expense = await member.PostAsync("/Expenses/New", ("HoldedAccountNumber", account), ("Note", "Screen draft"));
        var expenseId = Guid.Parse(expense.Split('/')[2]);
        var line = await member.PostAsync($"/Expenses/{expenseId}/Lines/Add", ("Description", "Screen invoice"),
            ("LineType", "Invoice"), ("Amount", "5"));

        static Guid Id(string redirect) => Guid.Parse(redirect.Split('/').Last());
        return new(budget.Id, category.Id, Id(grant), Id(campaign), Id(program), expenseId,
            Guid.Parse(line.Split('/')[4]), product.Id, Id(order), Id(application), document.Id,
            Guid.Parse(issue.Split('=').Last()), resource.Id);
    }
}
