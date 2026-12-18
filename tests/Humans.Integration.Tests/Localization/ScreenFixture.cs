using System.Net;
using System.Security.Claims;
using Humans.Base.Authorization;
using Humans.Base.Interfaces;
using Humans.Camps.Contracts;
using Humans.Integration.Tests.Infrastructure;
using Humans.Settings.Contracts;
using Humans.Shifts.Contracts;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NodaTime;
using NSubstitute;

namespace Humans.Integration.Tests.Localization;

/// <summary>One fresh integration database per fixture. Use the same provisioning paths as the UI.</summary>
internal sealed record ScreenFixture(
    Guid EventId, Guid PreviousEventId, IReadOnlyDictionary<string, Guid> People, string Team, Guid TeamId,
    Guid RotaId, Guid ShiftId, string Camp, Guid SeasonId, Guid LeadRoleId)
{
    internal static readonly string[] TicketHolders = ["volunteer", "coordinator", "barrio-1-lead", "shifts-admin"];

    public static void Configure(IWebHostBuilder builder)
    {
        builder.UseSetting("AllowedHosts", "127.0.0.1;localhost");
        builder.ConfigureTestServices(services =>
        {
            ScreenScenarios.Configure(services);
            services.Configure<MvcOptions>(options => options.Filters.Add(new ScreenResultFilter()));
            services.ConfigureHttpClientDefaults(client => client.ConfigurePrimaryHttpMessageHandler(
                () => new OfflineHandler()));
            var guide = Substitute.For<IGuideContentSource>();
            guide.GetMarkdownAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns("# Synthetic handbook");
            guide.GetMarkdownAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns("# Synthetic reference");
            guide.ListMarkdownPathsAsync(Arg.Any<CancellationToken>())
                .Returns(((IReadOnlyList<string>)Array.Empty<string>(), true));
            guide.ListMarkdownStemsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<string>());
            services.RemoveAll<IGuideContentSource>();
            services.AddSingleton(guide);
        });
    }

    // Kestrel's default transport follows redirects before the test factory can inspect them.
    internal static HttpClient Client(HumansWebApplicationFactory factory)
    {
        var address = factory.ClientOptions.BaseAddress;
        if (!string.Equals(address.Host, IPAddress.Loopback.ToString(), StringComparison.Ordinal))
            return factory.CreateClient(); // in-memory TestServer

        return new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        {
            BaseAddress = address
        };
    }

    public static async Task<ScreenFixture> CreateAsync(HumansWebApplicationFactory factory)
    {
        factory.ClientOptions.AllowAutoRedirect = false;
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var now = services.GetRequiredService<IClock>().GetCurrentInstant();
        var opening = now.InZone(DateTimeZoneProviders.Tzdb["Europe/Madrid"]).Date.PlusDays(90);
        var previousEventId = Guid.NewGuid();
        var previous = opening.PlusYears(-1);
        await services.GetRequiredService<IEventSettingsSeeding>().CreateActiveEventAsync(
            new EventSettingsInfo(previousEventId, "Past Screen Burn", previous.Year, "Europe/Madrid", previous,
                -14, 6, 9, new Dictionary<int, int>(), null, null));
        var eventId = Guid.NewGuid();
        await services.GetRequiredService<IEventSettingsSeeding>().CreateActiveEventAsync(
            new EventSettingsInfo(eventId, "Screen Test Burn", opening.Year, "Europe/Madrid", opening,
                -14, 6, 9, new Dictionary<int, int>(), null, null));

        // The barrio persona creates its season for the active event. The coordinator creates two teams.
        var people = new Dictionary<string, Guid>(StringComparer.Ordinal);
        string[] operators = ["admin", "consent-admin", "board", "users-admin", "teams-admin",
            "events-admin", "tickets-admin", "camps-admin", "finance-admin", "city-planning", "store-admin"];
        foreach (var slug in TicketHolders.Concat(operators))
        {
            using var client = Client(factory);
            using var response = await client.GetAsync($"/dev/login/{slug}");
            if (response.StatusCode != HttpStatusCode.Redirect)
                throw new InvalidOperationException($"Dev login for {slug} failed with {response.StatusCode}.");
            var addresses = await services.GetRequiredService<IUserEmailService>()
                .FindByAddressAsync($"dev-{slug}@localhost", aliased: false, verifiedOnly: true);
            people.Add(slug, addresses.Single().UserId);
        }

        var team = await services.GetRequiredService<ITeamService>().GetTeamBySlugAsync("dev-test-department")
            ?? throw new InvalidOperationException("The coordinator did not create a department.");
        var camp = await services.GetRequiredService<ICampService>().GetCampBySlugAsync("barrio-1")
            ?? throw new InvalidOperationException("The lead did not create a camp.");
        var season = camp.GetSeasonForEvent(eventId)
            ?? throw new InvalidOperationException("The camp has no active-event season.");
        var role = await services.GetRequiredService<ICampRoleSeeding>().GetDefinitionIdBySlugAsync(CampSeedRoles.CampLeadSlug)
            ?? throw new InvalidOperationException("No camp lead role.");

        // Shifts audits its plan writes, and an audit needs a caller; seeding runs off-request like the demo job.
        using var caller = services.GetRequiredService<ISystemCallerScope>().Enter(nameof(ScreenFixture));
        var shifts = services.GetRequiredService<IShiftSeeding>();
        await shifts.SetShiftBrowsingOpenAsync(eventId, isOpen: true);
        var rotaId = await shifts.CreateRotaAsync(new CreateRotaInput(
            team.Id, eventId, "Screen Test Rota", ShiftPriority.Normal, SignupPolicy.Public, RotaPeriod.Event, true));
        var shift = await shifts.CreateShiftAsync(new CreateShiftInput(
            rotaId, team.Id, "Screen Test Shift", 0, new LocalTime(10, 0), 4, 1, 4, false, false));
        if (!shift.Succeeded || shift.ShiftId is not { } shiftId)
            throw new InvalidOperationException(shift.Message);

        return new(eventId, previousEventId, people, team.Slug, team.Id, rotaId, shiftId, camp.Slug, season.Id, role);
    }

    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Outbound HTTP is disabled for synthetic screens.");
    }

    // Test host only. Distinguish the requested MVC action from a login, denial, exception or lookalike page.
    private sealed class ScreenResultFilter : IResultFilter
    {
        public void OnResultExecuting(ResultExecutingContext context)
        {
            var headers = context.HttpContext.Response.Headers;
            var route = context.RouteData.Values;
            headers["X-Screen-Culture"] = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            headers["X-Screen-Action"] = $"{route["controller"]}/{route["action"]}";
            headers["X-Screen-Result"] = context.Result.GetType().Name;
            headers["X-Screen-Actor"] = context.HttpContext.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous";
        }

        public void OnResultExecuted(ResultExecutedContext context) { }
    }
}
