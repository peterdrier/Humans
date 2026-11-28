using System.Net;
using AwesomeAssertions;
using Humans.Integration.Tests.Infrastructure;

namespace Humans.Integration.Tests.Controllers;

public class CalendarControllerTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    [HumansFact]
    public async Task Calendar_Anonymous_RedirectsToLogin()
    {
        var resp = await Client.GetAsync("/Calendar", Xunit.TestContext.Current.CancellationToken);

        // Cookie auth redirects unauthenticated requests to a login challenge.
        resp.StatusCode.Should().BeOneOf(HttpStatusCode.Redirect, HttpStatusCode.Found, HttpStatusCode.Unauthorized);
    }

    [HumansFact]
    public async Task Calendar_Volunteer_Renders()
    {
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Volunteer);

        var resp = await Client.GetAsync("/Calendar", Xunit.TestContext.Current.CancellationToken);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [HumansFact]
    public async Task Create_Volunteer_Renders()
    {
        // Calendar editing is open to any authenticated human; changes are audited.
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Volunteer);

        var resp = await Client.GetAsync("/Calendar/Event/Create", Xunit.TestContext.Current.CancellationToken);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [HumansFact]
    public async Task Agenda_Admin_Renders()
    {
        await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);

        var resp = await Client.GetAsync("/Calendar/Agenda", Xunit.TestContext.Current.CancellationToken);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
