using System.Net;
using AngleSharp.Html.Parser;
using AwesomeAssertions;
using Humans.Holded.Contracts;
using Humans.Integration.Tests.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using NSubstitute;

namespace Humans.Integration.Tests.Controllers;

public class FinancialStatementsTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    private const string Route = "/Finance/Statements";

    [HumansFact(Timeout = 120000)]
    public async Task Statements_Board_RendersBothPresentations()
    {
        var ledger = Substitute.For<IHoldedService>();
        var day = Instant.FromUtc(2026, 1, 1, 12, 0);
        var prior = Instant.FromUtc(2025, 1, 1, 12, 0);
        HoldedLedgerLineInfo[] journal =
        [
            new(1, 1, 57200001, prior, "apertura", null, 100m, 0m),
            new(1, 2, 10100000, prior, "apertura", null, 0m, 100m),
            new(2, 1, 57200001, day, "apertura", null, 100m, 0m),
            new(2, 2, 10100000, day, "apertura", null, 0m, 100m),
            new(3, 1, 57200001, day, "sale", null, 50m, 0m),
            new(3, 2, 75900001, day, "sale", null, 0m, 50m),
            new(4, 1, 62900130, day, "expense", null, 10m, 0m),
            new(4, 2, 57200001, day, "expense", null, 0m, 10m)
        ];
        ledger.GetLedgerSyncedAtAsync().Returns(day + Duration.FromDays(7));
        var balances = journal.GroupBy(l => l.AccountNum).ToDictionary(g => g.Key, g => g.Sum(l => l.Debit - l.Credit));
        ledger.GetAccountBalancesAsync().Returns(balances);
        ledger.GetChartAsync().Returns(balances.Select(a => new HoldedChartAccountInfo(a.Key, "Test", null, false, a.Value)).ToList());
        foreach (var number in balances.Keys)
            ledger.GetLedgerLinesAsync(number).Returns(journal.Where(l => l.AccountNum == number).ToList());

        await using var host = Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(
            services => services.AddSingleton(ledger)));
        using var client = host.CreateClient();
        await client.GetAsync($"/dev/login/{DevPersona.Board.Slug}");

        foreach (var (mode, report, line, amount) in new[]
        {
            ("Standard", "Balance", "Total assets", "140"),
            ("Standard", "Income", "Surplus or deficit", "40"),
            ("Standard", "Cash", "Closing cash", "140"),
            ("Standard", "NetAssets", "Closing net assets", "140"),
            ("Spain", "Balance", "Total activo", "140"),
            ("Spain", "Income", "J · Variación total", "40"),
            ("Spain", "Cash", "Efectivo final", "140")
        })
        {
            var html = await client.GetStringAsync($"{Route}?mode={mode}&report={report}&from=2026-01-01&to=2026-01-05");
            using var page = await new HtmlParser().ParseDocumentAsync(html);
            page.QuerySelector("#to")!.GetAttribute("value").Should().Be("2026-01-05");
            page.QuerySelectorAll("main tr").Should().Contain(r =>
                r.TextContent.Contains(line, StringComparison.Ordinal) && r.TextContent.Contains(amount, StringComparison.Ordinal));
            html.Should().Contain("/Holded/Accounts/");
            if (string.Equals(report, "Income", StringComparison.Ordinal)) html.Should().Contain("Buses");
            if (string.Equals(mode, "Spain", StringComparison.Ordinal)) html.Should().Contain("No presentar.");
            if (string.Equals(report, "Cash", StringComparison.Ordinal) && string.Equals(mode, "Standard", StringComparison.Ordinal))
                html.Should().Contain("/Holded/Entries/3");
        }
    }

    [HumansFact(Timeout = 120000)]
    public async Task Statements_Volunteer_DeniesAccess()
    {
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Volunteer);
        using var response = await Client.GetAsync(Route + "?mode=Spain&report=Cash");
        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location!.OriginalString.Should().Contain("AccessDenied");
    }
}
