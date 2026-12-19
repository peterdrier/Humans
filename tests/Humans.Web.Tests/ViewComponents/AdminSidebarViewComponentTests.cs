using Humans.Tickets.Contracts;
using System.Security.Claims;
using AwesomeAssertions;
using Humans.Base.Authorization;
using Humans.Base.Interfaces;
using Humans.Web.ViewComponents;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NodaTime;

namespace Humans.Web.Tests.ViewComponents;

public class AdminSidebarViewComponentTests
{
    /// <summary>
    /// Stand-in for the section-contributed nav: two items in one group, items sharing a controller with different
    /// actions, and a prod-gated group.
    /// </summary>
    private sealed class FakeNav : ISectionAdminNav
    {
        public IEnumerable<AdminNavGroup> Groups() =>
        [
            new("Tickets", [
                new("Tickets", "Ticket",   "Index", null, null, "icon", TicketsPolicies.Read),
                new("Scanner", "Scanner",  "Index", null, null, "icon", PolicyNames.ScannerAccess),
            ]),
            new("Debug", [
                new("Logs",     "Debug", "Logs",    null, null, "icon", PolicyNames.AdminOnly),
                new("DB stats", "Debug", "DbStats", null, null, "icon", PolicyNames.AdminOnly),
            ]),
            new("Sandbox", [
                new("Fixtures", "Sandbox", "Index", null, null, "icon", PolicyNames.AdminOnly,
                     EnvironmentGate: env => !env.IsProduction()),
            ]),
        ];
    }

    [HumansFact]
    public async Task Invoke_AuthorizationFails_HidesItem()
    {
        var auth = Substitute.For<IAuthorizationService>();
        auth.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), Arg.Any<string>())
            .Returns(AuthorizationResult.Failed());
        var sut = MakeSut(auth, "Home", "Index");
        var result = await sut.InvokeAsync() as ViewViewComponentResult;
        var model = result!.ViewData!.Model as AdminSidebarViewModel;
        model!.Groups.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Hides_Empty_Groups()
    {
        var auth = Substitute.For<IAuthorizationService>();
        // Allow only items in the Tickets group
        auth.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(),
                Arg.Is<string>(p => p == TicketsPolicies.Read))
            .Returns(AuthorizationResult.Success());
        auth.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(),
                Arg.Is<string>(p => p != TicketsPolicies.Read))
            .Returns(AuthorizationResult.Failed());
        var sut = MakeSut(auth, "Ticket", "Index");
        var result = await sut.InvokeAsync() as ViewViewComponentResult;
        var model = result!.ViewData!.Model as AdminSidebarViewModel;
        model!.Groups.Should().HaveCount(1);
        model.Groups.Single().Label.Should().Be("Tickets");
    }

    [HumansFact]
    public async Task Invoke_RouteData_MarksActiveItem()
    {
        var auth = AlwaysAllow();
        var sut = MakeSut(auth, "Ticket", "Index");
        var result = await sut.InvokeAsync() as ViewViewComponentResult;
        var model = result!.ViewData!.Model as AdminSidebarViewModel;
        var ticketsItem = model!.Groups.SelectMany(g => g.Items)
            .Single(i => string.Equals(i.Label, "Tickets", StringComparison.Ordinal));
        ticketsItem.IsActive.Should().BeTrue();
        var scannerItem = model.Groups.SelectMany(g => g.Items)
            .Single(i => string.Equals(i.Label, "Scanner", StringComparison.Ordinal));
        scannerItem.IsActive.Should().BeFalse();
    }

    [HumansFact]
    public async Task Invoke_ActiveItem_MatchesControllerAction()
    {
        // Regression: a controller-only match lit up every item under controller="Debug".
        var auth = AlwaysAllow();
        var sut = MakeSut(auth, "Debug", "Logs");
        var result = await sut.InvokeAsync() as ViewViewComponentResult;
        var model = result!.ViewData!.Model as AdminSidebarViewModel;
        var allItems = model!.Groups.SelectMany(g => g.Items).ToList();
        var activeItems = allItems.Where(i => i.IsActive).ToList();
        activeItems.Should().HaveCount(1);
        activeItems.Single().Label.Should().Be("Logs");
    }

    [HumansFact]
    public async Task Invoke_Rows_SortedLinkFirstVisible()
    {
        var sut = MakeSut(AlwaysAllow(), "Home", "Index");
        var result = await sut.InvokeAsync() as ViewViewComponentResult;
        var model = result!.ViewData!.Model as AdminSidebarViewModel;
        model!.Groups.Select(g => g.Label).Should().Equal("Debug", "Sandbox", "Tickets");
        model.Groups.Single(g => string.Equals(g.Label, "Debug", StringComparison.Ordinal)).First.Action.Should().Be("Logs");
    }

    [HumansFact]
    public async Task Invoke_Subpage_MarksGroupActive()
    {
        // /Scanner/Barcode is no nav item; it belongs under Scanner by controller.
        var sut = MakeSut(AlwaysAllow(), "Scanner", "Barcode");
        var result = await sut.InvokeAsync() as ViewViewComponentResult;
        var model = result!.ViewData!.Model as AdminSidebarViewModel;
        model!.Groups.Where(g => g.IsActive).Select(g => g.Label).Should().Equal("Tickets");
    }

    [HumansFact]
    public async Task Invoke_Production_HidesEnvironmentGatedGroup()
    {
        var env = Substitute.For<IWebHostEnvironment>();
        env.EnvironmentName.Returns("Production");
        var sut = MakeSut(AlwaysAllow(), "Home", "Index", env);
        var result = await sut.InvokeAsync() as ViewViewComponentResult;
        var model = result!.ViewData!.Model as AdminSidebarViewModel;
        model!.Groups.Should().NotContain(g => g.Label == "Sandbox");
    }

    [HumansFact]
    public async Task Invoke_DashboardRow_AdminRolesOnly()
    {
        // A team coordinator reaches the shell on /Shifts/Dashboard but not the /Admin dashboard.
        var auth = AlwaysAllow();
        auth.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), PolicyNames.AnyAdminRole)
            .Returns(AuthorizationResult.Failed());
        var result = await MakeSut(auth, "Ticket", "Index").InvokeAsync() as ViewViewComponentResult;
        (result!.ViewData!.Model as AdminSidebarViewModel)!.ShowDashboard.Should().BeFalse();

        result = await MakeSut(AlwaysAllow(), "Ticket", "Index").InvokeAsync() as ViewViewComponentResult;
        (result!.ViewData!.Model as AdminSidebarViewModel)!.ShowDashboard.Should().BeTrue();
    }

    [HumansFact]
    public async Task Invoke_DisabledFeature_OmitsGroupBeforeCounting()
    {
        var reads = 0;
        var nav = Substitute.For<ISectionAdminNav>();
        nav.Groups().Returns([
            new AdminNavGroup("Example", [
                new("Dashboard", "Example", "Index", null, null, "icon", PolicyNames.AnyAdminRole,
                    PillCount: _ => ValueTask.FromResult<int?>(++reads)) { IsEnabled = _ => false },
            ]),
        ]);
        var auth = AlwaysAllow();
        var sidebar = new AdminSidebarViewComponent(auth, MakeDevEnv(), new ServiceLocatorBuilder().Build(), [nav],
            NullLogger<AdminSidebarViewComponent>.Instance)
        { ViewComponentContext = MakeSut(auth, "Admin", "Index").ViewComponentContext };

        var result = (ViewViewComponentResult)await sidebar.InvokeAsync();

        ((AdminSidebarViewModel)result.ViewData!.Model!).Groups.Should().BeEmpty();
        reads.Should().Be(0);
    }

    [HumansFact]
    public async Task Invoke_OperationsDesk_ReusesAuthorizedQueues()
    {
        var auth = AlwaysAllow();
        auth.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), PolicyNames.AdminOnly)
            .Returns(AuthorizationResult.Failed());
        var reads = 0;
        var nav = Substitute.For<ISectionAdminNav>();
        nav.Groups().Returns([
            new AdminNavGroup("Example", [
                new("Visible", "Example", "Index", null, null, "icon", PolicyNames.AnyAdminRole,
                    PillCount: _ => ValueTask.FromResult<int?>(++reads)),
                new("Restricted", "Example", "Review", null, null, "icon", PolicyNames.AdminOnly,
                    PillCount: _ => ValueTask.FromResult<int?>(++reads)),
            ]),
        ]);
        var context = MakeSut(auth, "Admin", "Index").ViewComponentContext;
        var services = new ServiceLocatorBuilder().Build();
        var env = MakeDevEnv();
        var desk = new AdminSummaryViewComponent(auth, Substitute.For<IUserActivityTracker>(), services,
            [], [nav], env, NullLogger<AdminSummaryViewComponent>.Instance)
        { ViewComponentContext = context };
        var sidebar = new AdminSidebarViewComponent(auth, env, services, [nav],
            NullLogger<AdminSidebarViewComponent>.Instance)
        { ViewComponentContext = context };

        var view = (ViewViewComponentResult)await desk.InvokeAsync();
        await sidebar.InvokeAsync();

        var model = (AdminSummaryViewModel)view.ViewData!.Model!;
        var item = model.Groups.Single().Items.Single();
        item.Label.Should().Be("Visible");
        item.PillCount.Should().Be(1);
        reads.Should().Be(1);
    }

    [HumansFact]
    public async Task Invoke_Activity_UsesDistinctTrailingWindows()
    {
        var activity = Substitute.For<IUserActivityTracker>();
        activity.CountActiveWithin(Duration.FromMinutes(5)).Returns(3);
        activity.CountActiveWithin(Duration.FromHours(1)).Returns(8);
        activity.CountActiveWithin(Duration.FromHours(24)).Returns(17);

        var model = await OperationsAsync(AlwaysAllow(), activity);

        (model.ActiveFiveMinutes, model.ActiveHour, model.ActiveDay).Should().Be(("3", "8", "17"));
    }

    [HumansFact]
    public async Task Invoke_DeniedRow_SkipsItsRead()
    {
        var auth = AlwaysAllow();
        auth.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), PolicyNames.AdminOnly)
            .Returns(AuthorizationResult.Failed());
        var reads = 0;
        var link = new AdminNavItem("Allowed", null, null, null, "/allowed", "icon", null);
        var tile = new AdminTile("private", "Private", (_, _) =>
        {
            reads++;
            return ValueTask.FromResult<AdminTileValue?>(new("1"));
        }, PolicyNames.AdminOnly)
        { Tools = [link] };

        var model = await OperationsAsync(auth, Substitute.For<IUserActivityTracker>(), tile);

        reads.Should().Be(0);
        model.Rows.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Invoke_Tools_ApplyTheirOwnVisibilityRules()
    {
        var auth = AlwaysAllow();
        auth.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), PolicyNames.AdminOnly)
            .Returns(AuthorizationResult.Failed());
        var link = new AdminNavItem("Allowed", null, null, null, "/allowed", "icon", null);
        var row = new AdminTile("example", "Example", (_, _) => ValueTask.FromResult<AdminTileValue?>(new("4")))
        {
            Tools = [link, link with { Policy = PolicyNames.AdminOnly }, link with { RoleCheck = _ => false },
                link with { EnvironmentGate = env => env.IsProduction() }],
        };
        var shortcut = row with { Key = "shortcut", Value = null };

        var model = await OperationsAsync(auth, Substitute.For<IUserActivityTracker>(), row, shortcut);

        model.Rows.Single().Tools.Single().RawHref.Should().Be("/allowed");
        model.Shortcuts.Single().RawHref.Should().Be("/allowed");
    }

    [HumansFact]
    public async Task Invoke_FailedRead_OnlyReplacesItsMetric()
    {
        var row = new AdminTile("last", "Last", (_, _) => ValueTask.FromResult<AdminTileValue?>(new("4")), Weight: 10)
        {
            Tools = [new("Investigate", null, null, null, "/inspect", "icon", null)],
        };
        var failed = row with { Key = "failed", Weight = 1, Value = (_, _) => throw new InvalidOperationException() };
        var absent = row with { Key = "empty", Value = (_, _) => ValueTask.FromResult<AdminTileValue?>(null) };

        var model = await OperationsAsync(AlwaysAllow(), Substitute.For<IUserActivityTracker>(), row, failed, absent);

        model.Rows.Select(r => r.Value.Display).Should().Equal("—", "4");
        model.Rows[0].Value.Detail.Should().Be("unavailable");
        model.Rows[0].Tools.Single().RawHref.Should().Be("/inspect");
    }

    private static async Task<AdminSummaryViewModel> OperationsAsync(
        IAuthorizationService auth, IUserActivityTracker activity, params AdminTile[] tiles)
    {
        var contributor = Substitute.For<ISectionAdminTiles>();
        contributor.Tiles().Returns(tiles);
        var desk = new AdminSummaryViewComponent(auth, activity, new ServiceLocatorBuilder().Build(),
            [contributor], [], MakeDevEnv(), NullLogger<AdminSummaryViewComponent>.Instance)
        {
            ViewComponentContext = MakeSut(auth, "Admin", "Index").ViewComponentContext,
        };
        var view = (ViewViewComponentResult)await desk.InvokeAsync();
        return (AdminSummaryViewModel)view.ViewData!.Model!;
    }

    [HumansFact]
    public async Task Invoke_Tabs_ReuseItemChecks()
    {
        var auth = AlwaysAllow();
        var sidebar = MakeSut(auth, "Debug", "Logs");
        await sidebar.InvokeAsync();
        var tabs = new AdminTabsViewComponent(auth, MakeDevEnv(), new ServiceLocatorBuilder().Build(), [new FakeNav()],
            NullLogger<AdminTabsViewComponent>.Instance);
        tabs.ViewComponentContext = sidebar.ViewComponentContext;

        var result = await tabs.InvokeAsync() as ViewViewComponentResult;

        ((IReadOnlyList<AdminSidebarItemViewModel>)result!.ViewData!.Model!).Select(t => t.Label).Should().Equal("Logs", "DB stats");
        await auth.Received(1).AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), TicketsPolicies.Read);
    }

    private static IAuthorizationService AlwaysAllow()
    {
        var auth = Substitute.For<IAuthorizationService>();
        auth.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), Arg.Any<string>())
            .Returns(AuthorizationResult.Success());
        return auth;
    }

    private static AdminSidebarViewComponent MakeSut(
        IAuthorizationService auth, string controller, string action, IWebHostEnvironment? env = null)
    {
        env ??= MakeDevEnv();
        var sp = new ServiceLocatorBuilder().Build();
        var sut = new AdminSidebarViewComponent(auth, env, sp, [new FakeNav()], NullLogger<AdminSidebarViewComponent>.Instance);

        var viewContext = new Microsoft.AspNetCore.Mvc.Rendering.ViewContext
        {
            RouteData = new RouteData
            {
                Values = { ["controller"] = controller, ["action"] = action },
            },
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()) },
        };
        var componentContext = new ViewComponentContext { ViewContext = viewContext };
        sut.ViewComponentContext = componentContext;
        return sut;
    }

    private static IWebHostEnvironment MakeDevEnv()
    {
        var env = Substitute.For<IWebHostEnvironment>();
        env.EnvironmentName.Returns("Development");
        return env;
    }
}
