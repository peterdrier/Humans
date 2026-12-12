using Humans.Base.Enums;
using System.Globalization;
using Humans.Base.ViewComponents;
using Humans.Base.Extensions;
using Humans.Tickets.Domain;
using Humans.Tickets.Domain.Checkout;
using Humans.Tickets.Models;
using Humans.Tickets.Services.Dtos;
using Humans.Tickets.Contracts;
using Humans.Tickets.ViewComponents;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NodaTime;
using Xunit;

namespace Humans.Tickets.Tests.ViewComponents;

public class TicketDashboardViewTests
{
    [HumansFact]
    public async Task Index_RetiredVendor_RendersHistoricalReport()
    {
        var html = await RenderAsync("Index", new TicketDashboardViewModel
        {
            IsConfigured = false,
            Stats = new TicketDashboardStats { TicketsSold = 1, Revenue = 120m, SyncStatus = TicketSyncStatus.Running }
        });

        Assert.Contains("All-event sales", html, StringComparison.Ordinal);
        Assert.Contains("Gross Revenue", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Syncing...", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Full Re-sync", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Sync Now", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Ticket vendor not configured", html, StringComparison.Ordinal);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TicketStubLists_Voids_ComeLast(bool holdingsCard)
    {
        var stubs = new List<TicketStubInfo>
        {
            new("Aaron void", null, TicketAttendeeStatus.Void, null),
            new("Zoe active", null, TicketAttendeeStatus.Valid, null),
            new("alpha active", null, TicketAttendeeStatus.Valid, null)
        };
        object model = holdingsCard ? new TicketHoldingsViewModel(Guid.NewGuid(), ProfileCardViewMode.Self, 1, stubs) : stubs;
        var component = holdingsCard ? "TicketHoldings" : "MyTicketStubs";

        var html = await RenderAsync(component, model, viewPath:
            $"/Views/Shared/Components/{component}/Default.cshtml");

        var alpha = html.IndexOf("alpha active", StringComparison.Ordinal);
        var zoe = html.IndexOf("Zoe active", StringComparison.Ordinal);
        var voided = html.IndexOf("Aaron void", StringComparison.Ordinal);
        Assert.True(alpha >= 0 && zoe > alpha && voided > zoe);
    }

    [HumansFact]
    public async Task FeeTable_OrdersPaymentMethodsByStripeFeesDescending()
    {
        var html = await RenderAsync("Index", new TicketDashboardViewModel
        {
            IsConfigured = true,
            Stats = new TicketDashboardStats
            {
                FeesByPaymentMethod =
                [
                    new() { PaymentMethod = "Lower fees", TotalStripeFees = 2m },
                    new() { PaymentMethod = "Higher fees", TotalStripeFees = 20m }
                ]
            }
        });

        var higher = html.IndexOf("Higher fees", StringComparison.Ordinal);
        var lower = html.IndexOf("Lower fees", StringComparison.Ordinal);
        Assert.True(higher >= 0 && lower > higher);
    }

    [HumansTheory]
    [InlineData("Orders", "buyer@example.com")]
    [InlineData("Attendees", "attendee@example.com")]
    [InlineData("Codes", "EXAMPLE-CODE")]
    [InlineData("WhoHasntBought", "human@example.com")]
    [InlineData("SalesAggregates", "2026-07")]
    public async Task DashboardPages_RenderServiceRows(string page, string expected)
    {
        object model = page switch
        {
            "Orders" => new TicketOrdersViewModel { Orders = [new OrderRow { BuyerEmail = expected }] },
            "Attendees" => new TicketAttendeesViewModel { Attendees = [new AttendeeRow { AttendeeEmail = expected }] },
            "Codes" => new TicketCodeTrackingViewModel
            {
                Campaigns = [new CampaignCodeSummaryDto { CampaignTitle = "Example campaign" }],
                Data = new CodeTrackingData { Codes = [new CodeDetailDto { Code = expected }] },
            },
            "WhoHasntBought" => new WhoHasntBoughtViewModel { Humans = [new WhoHasntBoughtRowDto { Email = expected }] },
            "SalesAggregates" => new TicketSalesAggregates
            {
                WeeklySales = [new WeeklySalesAggregate { WeekLabel = "Example week" }],
                QuarterlySales = [new QuarterlySalesAggregate { QuarterLabel = "Example quarter" }],
                MonthlySales = [new MonthlySalesAggregate { MonthLabel = expected }],
                ByTicketType = [new TicketTypeSalesAggregate { TicketTypeName = "Example ticket" }],
                ByDiscountCampaign = [new DiscountCampaignAggregate { CampaignTitle = "Example campaign" }],
            },
            _ => throw new ArgumentOutOfRangeException(nameof(page)),
        };

        var html = await RenderAsync(page, model);
        Assert.Contains(expected, html, StringComparison.Ordinal);
        if (string.Equals(page, "SalesAggregates", StringComparison.Ordinal))
        {
            Assert.Contains("Example week", html, StringComparison.Ordinal);
            Assert.Contains("Example quarter", html, StringComparison.Ordinal);
            Assert.Contains("Example ticket", html, StringComparison.Ordinal);
            Assert.Contains("Example campaign", html, StringComparison.Ordinal);
        }
    }

    [HumansTheory]
    [InlineData(315, false)]
    [InlineData(400, true)]
    public async Task Attendees_RenderVipSplitOnlyAboveThreshold(int price, bool vip)
    {
        var model = new TicketAttendeesViewModel { Attendees = [new AttendeeRow { Price = price }] };
        var html = await RenderAsync("Attendees", model);
        Assert.Equal(vip, html.Contains("title=\"VIP ticket\"", StringComparison.Ordinal));
        Assert.Equal(vip, html.Contains("title=\"Taxable portion\"", StringComparison.Ordinal));
        if (vip)
        {
            Assert.Contains("315.00", html, StringComparison.Ordinal);
            Assert.Contains("85.00", html, StringComparison.Ordinal);
            Assert.DoesNotContain(").ToString", html, StringComparison.Ordinal);
        }
    }

    [HumansTheory]
    [MemberData(nameof(SupportedCultures.All), MemberType = typeof(SupportedCultures))]
    public async Task GuestOrders_Amount_UsesUiCulture(string culture)
    {
        var expected = $"{1234.5m.ToString("N2", CultureInfo.GetCultureInfo(culture))} USD";
        var orders = new List<UserTicketOrderSummary>
        {
            new("Buyer", Instant.FromUtc(2026, 7, 1, 12, 0), 2, 1234.5m, "USD"),
        };
        var html = await RenderAsync("GuestTicketOrders", orders, culture,
            "/Views/Shared/Components/GuestTicketOrders/Default.cshtml");

        Assert.Contains(System.Text.Encodings.Web.HtmlEncoder.Default.Encode(expected), html, StringComparison.Ordinal);
        Assert.DoesNotContain("€", html, StringComparison.Ordinal);
    }

    [HumansTheory]
    [MemberData(nameof(SupportedCultures.All), MemberType = typeof(SupportedCultures))]
    public async Task DashboardNumbers_Rendered_UseUiCulture(string language)
    {
        var ui = CultureInfo.GetCultureInfo(language);
        var count = 1234.ToString("N0", ui);
        var amount = 1234.5m.ToString("N2", ui);
        var taxable = 315m.ToString("N2", ui);
        var vip = 919.5m.ToString("N2", ui);
        var rate = $"{12.5m.ToString(ui)}%";
        var index = await RenderAsync("Index", new TicketDashboardViewModel
        {
            IsConfigured = true,
            TicketsRemaining = 1234,
            TotalCapacity = 1234,
            BreakEvenTarget = 1234,
            Stats = new TicketDashboardStats
            {
                TicketsSold = 1234,
                Revenue = 1234,
                NetRevenue = 1234,
                GrossAveragePrice = 1234.5m,
                TotalStripeFees = 1234,
                TotalApplicationFees = 1234,
                FeesByPaymentMethod = [new FeeBreakdownByMethod
                {
                    TotalAmount = 1234, TotalStripeFees = 1234.5m, TotalApplicationFees = 1234.5m,
                    EffectiveRate = 12.5m,
                }],
                RecentOrders = [new RecentOrder { Amount = 1234 }],
                DailySalesPoints = [new DailySales { Date = "2026-07-01", RollingAverage = 12.5m }],
            },
        }, language);
        Assert.True(index.Split(System.Text.Encodings.Web.HtmlEncoder.Default.Encode(count)).Length >= 8);
        Assert.True(index.Split(System.Text.Encodings.Web.HtmlEncoder.Default.Encode(amount)).Length >= 4);
        Assert.Contains(rate, index, StringComparison.Ordinal);
        Assert.Contains("\"rollingAverage\":12.5", index, StringComparison.Ordinal);

        var orders = await RenderAsync("Orders", new TicketOrdersViewModel
        {
            Orders = [new OrderRow
            {
                TotalAmount = 1234.5m, DiscountAmount = 1234.5m, DonationAmount = 1234.5m,
                VatAmount = 1234.5m, StripeFee = 1234.5m, ApplicationFee = 1234.5m,
            }],
        }, language);
        Assert.Equal(7, orders.Split(System.Text.Encodings.Web.HtmlEncoder.Default.Encode(amount)).Length);

        var attendees = await RenderAsync("Attendees", new TicketAttendeesViewModel
        {
            Attendees = [new AttendeeRow { Price = 1234.5m }],
        }, language);
        Assert.Contains(System.Text.Encodings.Web.HtmlEncoder.Default.Encode(amount), attendees, StringComparison.Ordinal);
        Assert.Contains(taxable, attendees, StringComparison.Ordinal);
        Assert.Contains(vip, attendees, StringComparison.Ordinal);

        var aggregates = await RenderAsync("SalesAggregates", new TicketSalesAggregates
        {
            WeeklySales = [new WeeklySalesAggregate
            {
                OrderCount = 1234, TicketsSold = 1234, GrossRevenue = 1234.5m,
                Donations = 1234.5m, VatAmount = 1234.5m, VipDonations = 1234.5m,
            }],
            QuarterlySales = [new QuarterlySalesAggregate
            {
                OrderCount = 1234, TicketsSold = 1234, GrossRevenue = 1234.5m,
                Donations = 1234.5m, VatAmount = 1234.5m, VipDonations = 1234.5m,
            }],
            MonthlySales = [new MonthlySalesAggregate
            {
                OrderCount = 1234, TicketsSold = 1234, GrossRevenue = 1234.5m,
                Donations = 1234.5m, VatAmount = 1234.5m, VipDonations = 1234.5m,
                StripeFees = 1234.5m, ApplicationFees = 1234.5m, RefundedGross = 1234.5m,
                TicketIncomeInclVat = 1234.5m,
            }],
            ByTicketType = [new TicketTypeSalesAggregate { Price = 1234.5m, TicketsSold = 1234, FaceValue = 1234.5m }],
            ByDiscountCampaign = [new DiscountCampaignAggregate
            {
                CodesGranted = 1234, CodesUsed = 1, TotalDiscount = 1234.5m,
            }],
        }, language);
        Assert.True(aggregates.Split(System.Text.Encodings.Web.HtmlEncoder.Default.Encode(amount)).Length >= 36);
    }

    /// <summary>Selling through Humans needs no ticket vendor sync: the card offers the buy page, not the vendor's shop.</summary>
    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MemberTicketCard_SellingInHumans_OffersBuyPage(bool vendorConfigured)
    {
        var html = await RenderAsync("MemberTicketStatus",
            new MemberTicketStatusViewModel(Guid.NewGuid(), vendorConfigured, 0, Guid.NewGuid(), null) { SellsInHumans = true },
            viewPath: "/Views/Shared/Components/MemberTicketStatus/Default.cshtml");

        Assert.Contains("Buy tickets", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Get your ticket", html, StringComparison.Ordinal);
        Assert.DoesNotContain("t info isn", html, StringComparison.Ordinal);
    }

    [HumansFact]
    public async Task MemberTicketCard_NothingSellingNoVendor_SaysNotConfigured()
    {
        var html = await RenderAsync("MemberTicketStatus",
            new MemberTicketStatusViewModel(Guid.NewGuid(), false, 0, Guid.NewGuid(), null),
            viewPath: "/Views/Shared/Components/MemberTicketStatus/Default.cshtml");

        Assert.Contains("t info isn", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Buy tickets", html, StringComparison.Ordinal);
    }

    [HumansFact]
    public async Task PlatformStatusPage_StuckOrders_AreListed()
    {
        var at = Instant.FromUtc(2027, 3, 1, 12, 0);
        var stuck = new TicketCheckoutOrder
        {
            Id = Guid.NewGuid(),
            PlatformKey = "pretix",
            State = TicketCheckoutOrderState.Pending,
            PlatformOrderId = "E:1",
            CreatedAt = at,
            ExpiresAt = at,
            TotalMinor = 22500,
        };
        var refund = new TicketCheckoutRefund
        {
            Id = Guid.NewGuid(),
            OrderId = stuck.Id,
            AmountMinor = 1000,
            State = RefundState.ManualRequired,
            FailureReason = "issue by hand",
        };
        var failed = new TicketCheckoutRefund
        {
            Id = Guid.NewGuid(),
            OrderId = stuck.Id,
            AmountMinor = 500,
            State = RefundState.Failed,
            FailureReason = "card expired",
        };
        var info = new Humans.Tickets.Services.Checkout.PlatformInfo("pretix", true,
            new PlatformSetup("pretix", "Self-hosted", null, [], "/Pretix/Webhook", []));
        var model = new Humans.Tickets.Controllers.PlatformStatusViewModel(
            new Humans.Tickets.Controllers.PlatformsViewModel([info], [], [], null),
            new Humans.Tickets.Services.Checkout.PlatformLedger(info, [stuck], [], [stuck], [refund], [failed]),
            "2027-03-01");

        var html = await RenderAsync("Platform", model, viewPath: "/Views/Tickets/Admin/Platforms/Index.cshtml");

        Assert.Contains("Stuck orders", html, StringComparison.Ordinal);
        Assert.Contains(stuck.Reference, html, StringComparison.Ordinal);
        Assert.Contains("issue by hand", html, StringComparison.Ordinal);
        Assert.Contains("Failed refunds", html, StringComparison.Ordinal);
        Assert.Contains("card expired", html, StringComparison.Ordinal);
    }

    private static async Task<string> RenderAsync(string page, object model, string cultureName = "en", string? viewPath = null)
    {
        using var culture = new CultureScope(cultureName);
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(TicketDashboardViewTests).Assembly.GetName().Name,
            EnvironmentName = "Testing",
        });
        builder.Services.AddLocalization();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddControllersWithViews()
            .AddApplicationPart(typeof(TicketsResource).Assembly)
            .AddApplicationPart(typeof(HumanViewComponent).Assembly);
        builder.Services.AddSingleton(Substitute.For<IUserService>());
        builder.Services.AddSingleton(Substitute.For<ITicketService>());
        builder.Services.AddSingleton(Substitute.For<Humans.Settings.Contracts.ISettingsService>());
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), Arg.Any<string>())
            .Returns(AuthorizationResult.Failed());
        builder.Services.AddSingleton(authorization);
        var url = Substitute.For<IUrlHelper>();
        url.Action(Arg.Any<UrlActionContext>()).Returns("/");
        var urls = Substitute.For<IUrlHelperFactory>();
        urls.GetUrlHelper(Arg.Any<ActionContext>()).Returns(url);
        builder.Services.AddSingleton(urls);
        await using var app = builder.Build();
        using var scope = app.Services.CreateScope();
        var services = scope.ServiceProvider;
        var engine = services.GetRequiredService<IRazorViewEngine>();
        var result = engine.GetView(null, viewPath ?? $"/Views/Ticket/{page}.cshtml", isMainPage: false);
        Assert.True(result.Success, string.Join(", ", result.SearchedLocations));
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.Path = $"/Tickets/{page}";
        var route = new RouteData();
        route.Values["controller"] = "Ticket";
        route.Values["action"] = page;
        var action = new ActionContext(http, route, new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
        var data = new ViewDataDictionary(services.GetRequiredService<IModelMetadataProvider>(), new ModelStateDictionary()) { Model = model };
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        var context = new ViewContext(action, result.View, data,
            new TempDataDictionary(http, Substitute.For<ITempDataProvider>()), writer, new HtmlHelperOptions());
        await result.View.RenderAsync(context);
        return writer.ToString();
    }
}
