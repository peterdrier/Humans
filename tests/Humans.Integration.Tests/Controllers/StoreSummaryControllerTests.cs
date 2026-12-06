using System.Net;
using AwesomeAssertions;
using Humans.Integration.Tests.Infrastructure;

namespace Humans.Integration.Tests.Controllers;

public class StoreSummaryControllerTests(HumansTestDatabase database)
    : IntegrationTestBase(database)
{
    [HumansFact(Timeout = 60000)]
    public async Task Summary_Volunteer_IsDenied()
    {
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Volunteer);

        var resp = await Client.GetAsync("/Store/Admin/Summary");

        ((int)resp.StatusCode).Should().BeOneOf(
            (int)HttpStatusCode.Forbidden,
            (int)HttpStatusCode.Found,
            (int)HttpStatusCode.Redirect);
    }

    [HumansFact(Timeout = 60000)]
    public async Task Summary_StoreAdmin_ShowsThreeSections()
    {
        await Factory.SignInAsFullyOnboardedAsync(Client, new DevPersona("store-admin"));

        var resp = await Client.GetAsync("/Store/Admin/Summary");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadAsStringAsync();
        body.Should().Contain("By counterparty");
        body.Should().Contain("By item");
        body.Should().Contain("Counterparties × products");
    }
}
