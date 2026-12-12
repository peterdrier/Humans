using System.Security.Claims;
using AwesomeAssertions;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using Humans.Base.Interfaces;
using Humans.Issues.Contracts;
using Humans.Web.Middleware;
using Humans.Web.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace Humans.Web.Tests.Middleware;

public sealed class PrivateUploadMiddlewareTests
{
    private readonly ClientStatsTracker _stats = new();

    [HumansTheory]
    [InlineData("/uploads/feedback/report/screenshot.png")]
    [InlineData("/uploads/profile-pictures/p.png")]
    [InlineData("/uploads/issues/125449f7-1898-4176-9aa4-c65b31d84765/screenshot.png")]
    public async Task InvokeAsync_PrivateUploadDenied_RecordsRedactedError(string path)
    {
        await RunAsync(path, "Volunteer");

        var error = _stats.GetErrorsSnapshot(10).Recent.Should().ContainSingle().Which;
        error.StatusCode.Should().Be(404);
        error.Url.Should().Be("/uploads/[private]");
    }

    [HumansTheory]
    [InlineData(null)]
    [InlineData("Volunteer")]
    [InlineData("Admin")]
    public async Task FeedbackScreenshots_AreNeverServed(string? role)
    {
        var (context, served, _) = await RunAsync("/uploads/feedback/report/screenshot.png", role);
        served.Should().BeFalse();
        context.Response.StatusCode.Should().Be(404);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IssueScreenshots_UseTheOwnerSectionsViewerScopedRead(bool allowed)
    {
        var (context, served, issues) = await RunAsync($"/uploads/issues/{IssueId}/screenshot.png", "Volunteer", allowed);
        served.Should().Be(allowed);
        context.Response.StatusCode.Should().Be(allowed ? 200 : 404);
        _stats.GetErrorsSnapshot(10).TotalErrors.Should().Be(allowed ? 0 : 1);
        await issues.Received(1).GetIssueByIdAsync(IssueId, Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData("/uploads/profile-pictures/p.png", false)]
    [InlineData(@"/../uploads\camps\..//profile-pictures/p.png", false)]
    [InlineData("/uploads/issues-public/p.png", true)]
    [InlineData("/uploads/camps/p.png", true)]
    [InlineData("/css/site.css", true)]
    public async Task OtherStaticPaths_KeepTheirExistingAccess(string path, bool allowed)
    {
        var (_, served, _) = await RunAsync(path, null);
        served.Should().Be(allowed);
    }

    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid IssueId = Guid.NewGuid();

    [HumansTheory]
    [InlineData("//uploads/feedback/report/screenshot.png")]
    [InlineData("/uploads/camps/../feedback/report/screenshot.png")]
    [InlineData("/UPLOADS/FEEDBACK/report/screenshot.png")]
    [InlineData("/uploads/issues")]
    [InlineData("/uploads/issues/not-an-id/screenshot.png")]
    public async Task PrivatePathAliasesAndMalformedIssuePaths_AreDenied(string path)
    {
        var (context, served, _) = await RunAsync(path, "Volunteer");
        served.Should().BeFalse();
        context.Response.StatusCode.Should().Be(404);
    }

    [HumansFact]
    public async Task IssueScreenshot_OtherFile_IsRejected()
    {
        var (context, served, _) = await RunAsync($"/uploads/issues/{IssueId}/other.png", "Admin", issueAllowed: true);
        served.Should().BeFalse();
        context.Response.StatusCode.Should().Be(404);
    }

    [HumansFact]
    public async Task IssueScreenshot_RejectsAnonymousRequests()
    {
        var (context, served, issues) = await RunAsync($"/uploads/issues/{IssueId}/screenshot.png", null, issueAllowed: true);
        served.Should().BeFalse();
        context.Response.StatusCode.Should().Be(404);
        await issues.DidNotReceiveWithAnyArgs().GetIssueByIdAsync(default, default!);
    }

    private async Task<(HttpContext Context, bool Served, IIssueTriage Issues)> RunAsync(
        string path, string? role, bool issueAllowed = false)
    {
        var principal = role is null ? new ClaimsPrincipal() : new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, UserId.ToString()), new Claim(ClaimTypes.Role, role)], "cookie"));
        var authentication = Substitute.For<IAuthenticationService>();
        authentication.AuthenticateAsync(Arg.Any<HttpContext>(), Arg.Any<string?>()).Returns(
            role is null ? AuthenticateResult.NoResult() : AuthenticateResult.Success(new AuthenticationTicket(principal, "cookie")));
        var issues = Substitute.For<IIssueTriage>();
        if (issueAllowed)
            issues.GetIssueByIdAsync(IssueId, Arg.Any<CancellationToken>()).Returns(
                new IssueDetail(IssueId, IssueStatus.Open, IssueCategory.Bug, null, "Title", "Description",
                    null, null, null, $"uploads/issues/{IssueId}/screenshot.png", UserId,
                    null, null, null, null, default, default, null, 0));
        var services = new ServiceCollection().AddLogging().AddSingleton(authentication).AddSingleton(issues)
            .AddSingleton<IClientStatsTracker>(_stats);
        services.AddAuthorization(options => options.AddPolicy(PolicyNames.AdminOnly, policy => policy.RequireRole(RoleNames.Admin)));
        using var provider = services.BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = provider };
        context.Request.Path = path;
        var served = false;
        context.Request.QueryString = new QueryString("?file=private");
        var app = new ApplicationBuilder(provider);
        app.UseMiddleware<PrivateUploadMiddleware>();
        app.UseMiddleware<ClientStatsMiddleware>();
        app.Run(_ => { served = true; return Task.CompletedTask; });
        await app.Build()(context);
        return (context, served, issues);
    }
}
