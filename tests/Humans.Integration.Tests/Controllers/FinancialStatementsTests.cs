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
        var close = Instant.FromUtc(2025, 12, 31, 12, 0);
        var june = Instant.FromUtc(2026, 6, 1, 12, 0);
        var sync = Instant.FromUtc(2026, 7, 1, 3, 0);
        var clock = Substitute.For<IClock>();
        clock.GetCurrentInstant().Returns(sync + Duration.FromHours(5));
        HoldedLedgerLineInfo[] journal =
        [
            new(1, 1, 57200001, prior, "apertura", null, 75m, 0m),
            new(1, 2, 10100000, prior, "apertura", null, 0m, 75m),
            new(5, 1, 57200001, prior, "sale", null, 85m, 0m),
            new(5, 2, 75900001, prior, "sale", null, 0m, 85m),
            new(6, 1, 62900130, close, "expense", null, 60m, 0m),
            new(6, 2, 57200001, close, "expense", null, 0m, 60m),
            new(7, 1, 75900001, close, "regularización", null, 85m, 0m),
            new(7, 2, 62900130, close, "regularización", null, 0m, 60m),
            new(7, 3, 12900000, close, "regularización", null, 0m, 25m),
            new(2, 1, 57200001, day, "apertura", null, 100m, 0m),
            new(2, 2, 10100000, day, "apertura", null, 0m, 75m),
            new(2, 3, 12900000, day, "apertura", null, 0m, 25m),
            new(3, 1, 57200001, day, "sale", null, 50m, 0m),
            new(3, 2, 75900001, day, "sale", null, 0m, 50m),
            new(4, 1, 62900130, day, "expense", null, 10m, 0m),
            new(4, 2, 57200001, day, "expense", null, 0m, 10m),
            new(8, 1, 57200001, june, "sale", null, 800m, 0m),
            new(8, 2, 75900001, june, "sale", null, 0m, 800m),
            new(9, 1, 62900130, june, "expense", null, 450m, 0m),
            new(9, 2, 57200001, june, "expense", null, 0m, 450m),
            new(10, 1, 21700000, june, "equipment", null, 180m, 0m),
            new(10, 2, 57200001, june, "equipment", null, 0m, 180m)
        ];
        ledger.GetLedgerSyncedAtAsync().Returns(sync);
        var balances = journal.GroupBy(l => l.AccountNum).ToDictionary(g => g.Key, g => g.Sum(l => l.Debit - l.Credit));
        ledger.GetAccountBalancesAsync().Returns(balances);
        ledger.GetChartAsync().Returns(balances.Select(a => new HoldedChartAccountInfo(a.Key, "Test", null, false, a.Value)).ToList());
        foreach (var number in balances.Keys)
            ledger.GetLedgerLinesAsync(number).Returns(journal.Where(l => l.AccountNum == number).ToList());

        await using var host = Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(ledger);
            services.AddSingleton(clock);
        }));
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
            page.QuerySelector("[aria-labelledby=period-label] [aria-current]")!.TextContent.Trim().Should().Be("Custom dates");
            page.QuerySelector("#to")!.GetAttribute("value").Should().Be("2026-01-05");
            page.QuerySelector("#statement-range")!.GetAttribute("aria-live").Should().Be("polite");
            page.QuerySelectorAll("#statement-result tr").Should().Contain(r =>
                r.TextContent.Contains(line, StringComparison.Ordinal) && r.TextContent.Contains(amount, StringComparison.Ordinal));
            html.Should().Contain("/Holded/Accounts/");
            if (string.Equals(report, "Income", StringComparison.Ordinal)) html.Should().Contain("Buses");
            if (string.Equals(mode, "Spain", StringComparison.Ordinal)) html.Should().Contain("No presentar.");
            if (string.Equals(report, "Cash", StringComparison.Ordinal) && string.Equals(mode, "Standard", StringComparison.Ordinal))
                html.Should().Contain("/Holded/Entries/3");
        }

        using var malformed = await client.GetAsync($"{Route}?period=custom&mode=Spain&report=Income&from=invalid");
        malformed.RequestMessage!.RequestUri!.Query.Should().Contain("mode=Spain").And.Contain("report=Income")
            .And.Contain("period=custom").And.NotContain("invalid");

        foreach (var (period, amount) in new[] { ("ytd", "390.00"), ("2025", "25.00") })
        {
            var html = await client.GetStringAsync($"{Route}?period={period}&mode=Spain&report=Income&from=2026-01-01&to=2026-01-05");
            using var page = await new HtmlParser().ParseDocumentAsync(html);
            var periods = page.QuerySelectorAll("[aria-labelledby=period-label] a");
            page.QuerySelector("#statement-dates").Should().BeNull();
            periods.Should().HaveCount(3);
            periods.Single(a => a.HasAttribute("aria-current")).GetAttribute("href").Should().Contain($"period={period}");
            foreach (var option in periods)
            {
                var href = option.GetAttribute("href");
                href.Should().Contain("mode=Spain").And.Contain("report=Income");
            }
            page.QuerySelector("[aria-labelledby=mode-label] [aria-current]")!.TextContent.Trim().Should().Be("España");
            page.QuerySelector("[aria-labelledby=report-label] [aria-current]")!.TextContent.Trim().Should().Be("Cuenta de resultados");
            page.QuerySelectorAll("main tr").Should().Contain(r =>
                r.TextContent.Contains("A.5 · Excedente del ejercicio", StringComparison.Ordinal)
                && r.TextContent.Contains(amount, StringComparison.Ordinal));
        }
    }

    [HumansFact(Timeout = 120000)]
    public async Task Statements_Volunteer_DeniesAccess()
    {
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Volunteer);
        using var response = await Client.GetAsync(Route + "?period=2025&mode=Spain&report=Cash");
        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location!.OriginalString.Should().Contain("AccessDenied");
    }
}
