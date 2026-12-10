using System.Net;
using System.Security.Claims;
using AwesomeAssertions;
using Humans.Base.Authorization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Base.Tests.Authorization;

public sealed class CurrentUserContextTests
{
    [HumansFact]
    public async Task UserId_CookieRequest_ReturnsOwner()
    {
        var owner = Guid.NewGuid();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddHttpContextAccessor().AddSingleton<CurrentUserContext>();
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie();
        await using var app = builder.Build();
        app.UseAuthentication();
        app.MapGet("/sign-in", (HttpContext http) => http.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, owner.ToString())], CookieAuthenticationDefaults.AuthenticationScheme))));
        app.MapGet("/caller", (CurrentUserContext caller) => caller.UserId?.ToString() ?? "none");
        await app.StartAsync();
        var baseUri = new Uri(app.Urls.Single());
        using var http = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() });

        var before = await http.GetStringAsync(new Uri(baseUri, "/caller"));
        (await http.GetAsync(new Uri(baseUri, "/sign-in"))).EnsureSuccessStatusCode();
        var after = await http.GetStringAsync(new Uri(baseUri, "/caller"));

        before.Should().Be("none");
        after.Should().Be(owner.ToString());
    }

    [HumansFact]
    public void UserId_AnonymousRequest_ReturnsNull()
    {
        var context = Context(new DefaultHttpContext());

        context.UserId.Should().BeNull();
        context.SystemName.Should().BeNull();
    }

    [HumansFact]
    public void RequireUserId_AnonymousRequest_Throws()
    {
        var context = Context(new DefaultHttpContext());

        context.Invoking(c => c.RequireUserId()).Should().Throw<AccessDeniedException>();
    }

    [HumansFact]
    public void RequireUserId_NoRequest_Throws()
    {
        var context = Context(null);

        context.Invoking(c => c.RequireUserId()).Should().Throw<AccessDeniedException>();
    }

    [HumansFact]
    public void Enter_UntilDisposed_NamesSystemCaller()
    {
        var context = Context(null);

        string? inside;
        using (context.Enter("x"))
            inside = context.SystemName;

        inside.Should().Be("x");
        context.SystemName.Should().BeNull();
    }

    [HumansFact]
    public void Enter_SignedInRequest_HidesPerson()
    {
        var context = Context(SignedIn(Guid.NewGuid()));

        using var scope = context.Enter("x");

        context.UserId.Should().BeNull();
        context.Invoking(c => c.RequireUserId()).Should().Throw<AccessDeniedException>();
    }

    [HumansFact]
    public async Task Enter_OtherAsyncFlow_NotVisible()
    {
        var context = Context(null);
        using var entered = new SemaphoreSlim(0);
        using var read = new SemaphoreSlim(0);

        var system = Task.Run(async () =>
        {
            using var scope = context.Enter("x");
            entered.Release();
            await read.WaitAsync();
            return context.SystemName;
        });
        var other = Task.Run(async () =>
        {
            await entered.WaitAsync();
            var name = context.SystemName;
            read.Release();
            return name;
        });

        (await other).Should().BeNull();
        (await system).Should().Be("x");
    }

    private static CurrentUserContext Context(HttpContext? http) => new(new HttpContextAccessor { HttpContext = http });

    private static DefaultHttpContext SignedIn(Guid userId) =>
        new()
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "Test")),
        };
}
