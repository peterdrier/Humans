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

public class TaxFormsTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    private const string Route = "/Finance/TaxForms?year=2026&quarter=";

    [HumansFact(Timeout = 120000)]
    public async Task TaxForms_Board_RendersLedgerComparison()
    {
        var ledger = Substitute.For<IHoldedService>();
        var day = Instant.FromUtc(2026, 8, 1, 12, 0);
        HoldedLedgerLineInfo[] journal =
        [
            new(1, 1, 43000000, day, "sale", null, 121m, 0m),
            new(1, 2, 70500000, day, "sale", null, 0m, 100m),
            new(1, 3, 47700000, day, "sale", null, 0m, 21m),
            new(2, 1, 62300000, day, "fee", null, 50m, 0m),
            new(2, 2, 47200000, day, "fee", null, 10.50m, 0m),
            new(2, 3, 47510000, day, "fee", null, 0m, 7.50m),
            new(2, 4, 57200001, day, "fee", null, 0m, 53m)
        ];
        ledger.GetLedgerSyncedAtAsync(Arg.Any<CancellationToken>()).Returns(Instant.FromUtc(2027, 1, 2, 12, 0));
        var balances = journal.GroupBy(l => l.AccountNum).ToDictionary(g => g.Key, g => g.Sum(l => l.Debit - l.Credit));
        ledger.GetAccountBalancesAsync(Arg.Any<CancellationToken>()).Returns(balances);
        ledger.GetChartAsync(Arg.Any<CancellationToken>()).Returns(balances.Select(a =>
            new HoldedChartAccountInfo(a.Key, "Test", null, false, a.Value)).ToList());
        foreach (var number in balances.Keys)
            ledger.GetLedgerLinesAsync(number, Arg.Any<CancellationToken>()).Returns(journal.Where(l => l.AccountNum == number).ToList());

        await using var host = Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(
            services => services.AddSingleton(ledger)));
        using var client = host.CreateClient();
        await client.GetAsync($"/dev/login/{DevPersona.Board.Slug}");

        var html = await client.GetStringAsync(Route + "3");
        using var page = await new HtmlParser().ParseDocumentAsync(html);
        page.QuerySelector("main .alert-warning")?.TextContent.Should().NotContain("Check Holded");
        html.Should().Contain("Professional fee candidate");
        page.QuerySelectorAll("#comparison input[data-book]").Select(i => i.GetAttribute("data-book"))
            .Should().Equal("21.00", "10.50", "10.50", "7.50");
        page.QuerySelectorAll("form #comparison input, #comparison input[name]").Should().BeEmpty();
        html.Should().Contain("/Holded/Entries/2").And.Contain("/Holded/Accounts/47700000");
        var annual = await client.GetStringAsync(Route + "0");
        annual.Should().Contain("Quarterly figures").And.Contain("No mirrored entries in Q1");
        var invalid = await client.GetStringAsync(Route + "5");
        invalid.Should().Contain("Invalid tax period").And.Contain("Show figures");
    }

    [HumansFact(Timeout = 120000)]
    public async Task TaxForms_Volunteer_DeniesAccess()
    {
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Volunteer);
        using var response = await Client.GetAsync(Route + "3");
        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location!.OriginalString.Should().Contain("AccessDenied");
    }
}
