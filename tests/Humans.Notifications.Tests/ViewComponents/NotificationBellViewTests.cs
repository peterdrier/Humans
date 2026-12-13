using System.Globalization;
using System.Resources;
using System.Text.Encodings.Web;
using AwesomeAssertions;
using Humans.Base.Extensions;
using Humans.Base.ViewComponents;
using Humans.Notifications.Models;
using Humans.Notifications.Services;
using NodaTime;
using NodaTime.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Humans.Notifications.Tests.ViewComponents;

public class NotificationBellViewTests
{
    [HumansTheory]
    [Xunit.MemberData(nameof(SupportedCultures.All), MemberType = typeof(SupportedCultures))]
    public async Task Bell_SuppliesLocalizedPopupFailureText(string language)
    {
        using var culture = new CultureScope(language);
        var message = new ResourceManager(typeof(NotificationsResource))
            .GetString("Notifications_Popup_LoadError", CultureInfo.CurrentUICulture)!;
        var html = await RenderAsync("/Views/Shared/Components/NotificationBell/Default.cshtml",
            new NotificationBadgeViewModel(2, false));

        html.Should().Contain($"data-load-error=\"{HtmlEncoder.Default.Encode(message)}\"");
    }

    [HumansFact]
    public async Task Row_NoLink_RendersEscapedTitleWithReceipt()
    {
        var now = Instant.FromUtc(2026, 11, 3, 1, 0);
        var row = new NotificationRowDto(Guid.NewGuid(), "News <script>", null, null,
            Contracts.NotificationPriority.Normal, TestSources.Plain.Name,
            Contracts.NotificationClass.Informational, now, false);
        var html = await RenderAsync("/Views/Notifications/_NotificationRow.cshtml", row,
            services => services.AddSingleton<IClock>(new FakeClock(now)));
        html.Should().Contain("data-mark-read").And.Contain("News &lt;script&gt;").And.NotContain("<script>");
    }

    private static async Task<string> RenderAsync(
        string path, object model, Action<IServiceCollection>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(NotificationBellViewTests).Assembly.GetName().Name,
            EnvironmentName = "Testing",
        });
        builder.Services.AddLocalization();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddControllersWithViews()
            .AddApplicationPart(typeof(NotificationsResource).Assembly)
            .AddApplicationPart(typeof(HumanViewComponent).Assembly)
            .AddViewLocalization();
        var url = Substitute.For<IUrlHelper>();
        url.Action(Arg.Any<UrlActionContext>()).Returns("/");
        var urls = Substitute.For<IUrlHelperFactory>();
        urls.GetUrlHelper(Arg.Any<ActionContext>()).Returns(url);
        builder.Services.AddSingleton(urls);
        configure?.Invoke(builder.Services);
        await using var app = builder.Build();
        using var scope = app.Services.CreateScope();
        var services = scope.ServiceProvider;
        var result = services.GetRequiredService<IRazorViewEngine>()
            .GetView(null, path, isMainPage: false);
        result.Success.Should().BeTrue();
        var http = new DefaultHttpContext { RequestServices = services, User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Name, "viewer")], "test")) };
        var action = new ActionContext(http, new RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
        var data = new ViewDataDictionary(services.GetRequiredService<IModelMetadataProvider>(), new ModelStateDictionary())
        {
            Model = model,
        };
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        var context = new ViewContext(action, result.View!, data,
            new TempDataDictionary(http, Substitute.For<ITempDataProvider>()), writer, new HtmlHelperOptions());

        await result.View!.RenderAsync(context);

        return writer.ToString();
    }
}
