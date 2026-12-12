using System.Security.Claims;
using AwesomeAssertions;
using Humans.Base.Authorization;
using Humans.Workgroups.Domain;
using Humans.Workgroups.Services;
using Humans.Workgroups.ViewComponents;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.Workgroups.Tests.ViewComponents;

public sealed class CommunityWorkgroupsViewComponentTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 12, 12, 12, 0);
    private readonly IWorkgroupService _workgroups = Substitute.For<IWorkgroupService>();

    [HumansFact]
    public async Task InvokeAsync_ActivityWindow_CountsActiveGroups()
    {
        var cutoff = Now - Duration.FromDays(30);
        _workgroups.GetRegisterAsync().Returns([
            Group(WorkgroupStatus.Active, cutoff),
            Group(WorkgroupStatus.Active, cutoff - Duration.FromDays(1)),
            Group(WorkgroupStatus.Active, null),
            Group(WorkgroupStatus.Dormant, Now),
        ]);

        var result = await Build(allowed: true).InvokeAsync();

        var model = result.Should().BeOfType<ViewViewComponentResult>().Which.ViewData!.Model;
        model.Should().Be(((int?)1, 3));
    }

    [HumansFact]
    public async Task InvokeAsync_Unauthorized_SkipsRegisterRead()
    {
        var result = await Build(allowed: false).InvokeAsync();

        result.Should().BeOfType<ContentViewComponentResult>().Which.Content.Should().BeEmpty();
        await _workgroups.DidNotReceiveWithAnyArgs().GetRegisterAsync();
    }

    private static WorkgroupInfo Group(WorkgroupStatus status, Instant? meetingStart) =>
        new(Guid.NewGuid(), "group", "Group", "Purpose", "Report", WorkgroupDeliverableKind.Report,
            WorkgroupAudience.Board, null, status, null, null, null, null, Now, Now, null,
            [], meetingStart is { } start
                ? [new(Guid.NewGuid(), "Meeting", start, start + Duration.FromHours(1), null, null, true, null, null)]
                : [], [], [], null, null, null);

    private CommunityWorkgroupsViewComponent Build(bool allowed)
    {
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), PolicyNames.BoardOrAdmin)
            .Returns(allowed ? AuthorizationResult.Success() : AuthorizationResult.Failed());

        return new CommunityWorkgroupsViewComponent(authorization, _workgroups, new FakeClock(Now),
            NullLogger<CommunityWorkgroupsViewComponent>.Instance)
        {
            ViewComponentContext = new ViewComponentContext
            {
                ViewContext = new ViewContext { HttpContext = new DefaultHttpContext() },
            },
        };
    }
}
