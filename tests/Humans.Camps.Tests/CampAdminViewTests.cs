using System.Security.Claims;
using System.Text.Encodings.Web;
using AngleSharp.Html.Parser;
using AwesomeAssertions;
using Humans.Base.ViewComponents;
using Humans.Base.Enums;
using Humans.Camps.ViewComponents;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Humans.Camps.Tests;

public class CampAdminViewTests
{
    [HumansFact]
    public async Task DirectorySearch_Label_TargetsSearchInput()
    {
        var html = await RenderAsync("Index", new CampIndexViewModel(), "Camp");
        var document = await new HtmlParser().ParseDocumentAsync(html);
        var search = document.QuerySelector("input[type=search]")!;

        document.QuerySelector($"label[for='{search.Id}']").Should().NotBeNull();
    }

    [HumansTheory]
    [Xunit.InlineData(false, false)]
    [Xunit.InlineData(false, true)]
    [Xunit.InlineData(true, false)]
    [Xunit.InlineData(true, true)]
    public async Task DescriptionPreviews_PreserveWholeSurrogatePairs(bool withdrawn, bool fits)
    {
        var prefix = new string('a', fits ? 98 : 99);
        var camp = new CampCardViewModel
        {
            Id = Guid.NewGuid(),
            SeasonId = Guid.NewGuid(),
            Name = "Camp",
            Slug = "camp",
            BlurbShort = prefix + "😀tail",
        };
        var model = new CampAdminViewModel();
        if (withdrawn) model.WithdrawnCamps.Add(camp);
        else model.PendingCamps.Add(camp);
        var html = await RenderAsync("Index", model);

        html.Should().Contain(HtmlEncoder.Default.Encode(prefix + (fits ? "😀" : "") + "..."));
        camp.BlurbShort.Should().Be(prefix + "😀tail");
    }

    [HumansFact]
    public async Task SummaryFooterAndEarlyEntryCard_ShareActiveEventTotals()
    {
        var model = new CampAdminViewModel
        {
            AllCampSummaries =
            [
                new() { Name = "A", Slug = "a", MemberCount = 3, JoinedMemberCount = 2, EeGrantedCount = 3, EeSlotCount = 4 },
                new() { Name = "B", Slug = "b", MemberCount = 5, JoinedMemberCount = 4, EeGrantedCount = 8, EeSlotCount = 6 },
            ],
        };

        var html = await RenderAsync("Index", model);
        var document = await new HtmlParser().ParseDocumentAsync(html);
        var footer = document.QuerySelectorAll("tfoot td").Select(cell => cell.TextContent.Trim()).ToList();

        footer.Should().Equal("Totals", "", "8", "6", "", "", "", "11 / 10", "");
        document.Body!.TextContent.Should().Contain("11 granted").And.Contain("10 configured slots").And.Contain("over cap");
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task MemberGrantButtons_UseCapacityIncludingConsumedGrants(bool hasCapacity)
    {
        var model = new CampEditViewModel
        {
            EeSlotCount = 2,
            EeGrantedCount = 1,
            HasEarlyEntryCapacity = hasCapacity,
            ActiveMembers =
            [
                new() { CampMemberId = Guid.NewGuid(), HasEarlyEntry = false },
                new() { CampMemberId = Guid.NewGuid(), HasEarlyEntry = true },
            ],
        };
        var html = await RenderAsync("Members", model, "Camp");
        var document = await new HtmlParser().ParseDocumentAsync(html);
        var grant = document.QuerySelector("input[name=granted][value=true]")!.ParentElement!.QuerySelector("button")!;
        var revoke = document.QuerySelector("input[name=granted][value=false]")!.ParentElement!.QuerySelector("button")!;

        grant.HasAttribute("disabled").Should().Be(!hasCapacity);
        revoke.HasAttribute("disabled").Should().BeFalse();
    }

    [HumansFact]
    public async Task SeasonLinks_SelectedEvent_KeepEvent()
    {
        var selected = new CampEventRegistration(Guid.NewGuid(), "Autumn", 2026, false);
        var edit = new CampEditViewModel { Slug = "camp", EventSettingsId = selected.EventSettingsId };
        var pages = new (string Controller, string Page, object Model)[]
        {
            ("Camp", "Edit", edit),
            ("Camp", "Members", edit),
            ("CampCompliance", "Compliance", new CampComplianceViewModel
            {
                Event = selected, EventOptions = [selected], Roles = [],
                Rows = [new("Camp", "camp", 1, 1, [])],
            }),
            ("CampAdmin", "RoleDrillDown", new CampRoleDrillDownViewModel
            {
                RouteKey = "lead", RoleName = "Lead", Event = selected, EventOptions = [selected],
                Camps = [new("Camp", "camp", [])],
            }),
        };

        foreach (var (controller, page, model) in pages)
        {
            var html = await RenderAsync(page, model, controller);
            var document = await new HtmlParser().ParseDocumentAsync(html);
            var links = document.QuerySelectorAll("a[href]")
                .Select(link => link.GetAttribute("href")!)
                .Where(href => href.Contains("slug=camp", StringComparison.Ordinal)).ToList();

            links.Should().Contain(href => href.StartsWith("/Camp/SeasonDetails?", StringComparison.Ordinal), page);
            links.Where(href => href.StartsWith("/Camp/SeasonDetails?", StringComparison.Ordinal))
                .Should().OnlyContain(href => href.Contains($"eventSettingsId={selected.EventSettingsId}", StringComparison.Ordinal), page);
            links.Should().NotContain(href => href.StartsWith("/Camp/Details?", StringComparison.Ordinal), page);
        }
    }

    [HumansFact]
    public async Task MyCamps_FutureMembership_LinksToEvent()
    {
        var active = new CampEventRegistration(Guid.NewGuid(), "Spring", 2026, false);
        var future = new CampEventRegistration(Guid.NewGuid(), "Autumn", 2026, true);
        var userId = Guid.NewGuid();
        var camp = CampService.CreateCampInfo(new Camp
        {
            Slug = "camp",
            Seasons = [new CampSeason
            {
                EventSettingsId = future.EventSettingsId, Name = "Autumn Camp", Year = 2026,
                Members = [new CampMember { UserId = userId, Status = CampMemberStatus.Active }],
            }],
        });
        var camps = Substitute.For<ICampManagement>();
        camps.GetSettingsAsync().Returns(new CampSettingsInfo(2026, [2026])
        {
            ActiveEventSettingsId = active.EventSettingsId,
            Events = [active, future],
        });
        camps.GetCampsForEventAsync(active.EventSettingsId).Returns([]);
        camps.GetCampsForEventAsync(future.EventSettingsId).Returns([camp]);
        var component = new MyCampsViewComponent(camps, NullLogger<MyCampsViewComponent>.Instance)
        {
            ViewComponentContext = new Microsoft.AspNetCore.Mvc.ViewComponents.ViewComponentContext
            {
                ViewContext = new ViewContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity(
                            [new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "test")),
                    },
                    ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary()),
                },
            },
        };

        var result = await component.InvokeAsync(userId, ProfileCardViewMode.Self);
        var view = result.Should().BeOfType<Microsoft.AspNetCore.Mvc.ViewComponents.ViewViewComponentResult>().Subject;
        var html = await RenderAsync("Default", view.ViewData!.Model!, "Shared/Components/MyCamps");
        var document = await new HtmlParser().ParseDocumentAsync(html);
        var link = document.QuerySelector("a")!;

        link.TextContent.Trim().Should().Be("Autumn Camp");
        link.GetAttribute("href").Should().StartWith("/Camp/SeasonDetails?")
            .And.Contain($"eventSettingsId={future.EventSettingsId}");
    }

    [HumansFact]
    public async Task MyCamps_UnansweredPlan_DefaultsToPrivate()
    {
        var eventId = Guid.NewGuid();
        var campId = Guid.NewGuid();
        var camp = CampService.CreateCampInfo(new Camp
        {
            Id = campId,
            Slug = "autumn",
            Seasons = [new CampSeason
            {
                CampId = campId, EventSettingsId = eventId, Name = "Autumn Camp", Year = 2026,
                Status = CampSeasonStatus.Active,
            }],
        });
        var model = new MyCampsViewModel
        {
            Plan = new MyCampingPlan(eventId, "Autumn", null, CampingVisibility.Private, null, false, camp.Seasons),
        };
        var html = await RenderAsync("Default", model, "Shared/Components/MyCamps");
        var document = await new HtmlParser().ParseDocumentAsync(html);
        var form = document.QuerySelector("#camping-plans details[open] form")!;
        form.QuerySelectorAll("input[name=choice]").Select(input => input.GetAttribute("value"))
            .Should().Equal("Named", "Free", "Decline");
        form.QuerySelector("input[name=visibility][checked]")!.GetAttribute("value").Should().Be("Private");
        form.QuerySelector("input[name=eventSettingsId]")!.GetAttribute("value").Should().Be(eventId.ToString());
        form.QuerySelector($"option[value='{campId}']")!.TextContent.Should().Be("Autumn Camp");
        form.QuerySelector("input[name=__RequestVerificationToken]").Should().NotBeNull();
    }

    private static async Task<string> RenderAsync(string page, object model, string controller = "CampAdmin")
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(CampAdminViewTests).Assembly.GetName().Name,
            EnvironmentName = "Testing",
        });
        builder.Services.AddLocalization();
        builder.Services.AddSingleton(Substitute.For<IUserService>());
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddControllersWithViews()
            .AddApplicationPart(typeof(CampsResource).Assembly)
            .AddApplicationPart(typeof(HumanViewComponent).Assembly);
        var url = Substitute.For<IUrlHelper>();
        url.Action(Arg.Any<UrlActionContext>()).Returns(call =>
        {
            var target = call.Arg<UrlActionContext>();
            var values = new RouteValueDictionary(target.Values);
            return $"/{target.Controller ?? controller}/{target.Action}?{string.Join('&', values.Select(value => $"{value.Key}={value.Value}"))}";
        });
        var urls = Substitute.For<IUrlHelperFactory>();
        urls.GetUrlHelper(Arg.Any<ActionContext>()).Returns(url);
        builder.Services.AddSingleton(urls);
        await using var app = builder.Build();
        using var scope = app.Services.CreateScope();
        var services = scope.ServiceProvider;
        var result = services.GetRequiredService<IRazorViewEngine>()
            .GetView(null, $"/Views/{controller}/{page}.cshtml", isMainPage: false);
        result.Success.Should().BeTrue();
        var http = new DefaultHttpContext { RequestServices = services };
        var route = new RouteData();
        route.Values["controller"] = controller;
        route.Values["action"] = page;
        var action = new ActionContext(http, route, new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
        var data = new ViewDataDictionary(services.GetRequiredService<IModelMetadataProvider>(), new ModelStateDictionary()) { Model = model };
        using var writer = new StringWriter();
        var context = new ViewContext(action, result.View!, data,
            new TempDataDictionary(http, Substitute.For<ITempDataProvider>()), writer, new HtmlHelperOptions());

        await result.View!.RenderAsync(context);
        if (((RazorView)result.View).RazorPage.SectionWriters.TryGetValue("Crumbs", out var crumbs))
            await crumbs();

        return writer.ToString();
    }
}
