using System.Security.Claims;
using AwesomeAssertions;
using Humans.Base.Authorization;
using Humans.Base.Extensions;
using Humans.Google.Services;
using Humans.Google.ViewComponents;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NSubstitute;

namespace Humans.Google.Tests;

public sealed class CommunityGoogleActivityViewComponentTests
{
    private readonly IGoogleSyncLogService _syncLog = Substitute.For<IGoogleSyncLogService>();
    private readonly IGoogleSyncManagement _sync = Substitute.For<IGoogleSyncManagement>();

    [HumansFact]
    public async Task InvokeAsync_Admin_ShowsLatestSuccess()
    {
        var latest = Instant.FromUtc(2026, 12, 12, 14, 30);
        _syncLog.GetRecentAsync(null, null, null, null, true, null).Returns([
            new(default, latest, "", null, "", "", default, true, null),
            new(default, latest - Duration.FromDays(1), "", null, "", "", default, true, null),
        ]);
        _sync.GetPendingSyncEventCountAsync().Returns(5);

        var result = await Build(allowed: true).InvokeAsync();

        var model = result.Should().BeOfType<ViewViewComponentResult>().Which.ViewData!.Model;
        model.Should().Be((latest.ToDateTime(DateTimeZone.Utc), (int?)5));
    }

    [HumansFact]
    public async Task InvokeAsync_NonAdmin_SkipsSyncReads()
    {
        var result = await Build(allowed: false).InvokeAsync();

        result.Should().BeOfType<ContentViewComponentResult>().Which.Content.Should().BeEmpty();
        await _syncLog.DidNotReceiveWithAnyArgs().GetRecentAsync(null, null, null, null, true, null);
        await _sync.DidNotReceiveWithAnyArgs().GetPendingSyncEventCountAsync();
    }

    private CommunityGoogleActivityViewComponent Build(bool allowed)
    {
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), PolicyNames.AdminOnly)
            .Returns(allowed ? AuthorizationResult.Success() : AuthorizationResult.Failed());

        return new CommunityGoogleActivityViewComponent(authorization, _syncLog, _sync,
            NullLogger<CommunityGoogleActivityViewComponent>.Instance)
        {
            ViewComponentContext = new ViewComponentContext
            {
                ViewContext = new ViewContext { HttpContext = new DefaultHttpContext() },
            },
        };
    }
}
