using Humans.Base.Authorization;
using AwesomeAssertions;
using Humans.Base.Interfaces;
using Humans.Users.Contracts;
using Humans.Workgroups.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Humans.Workgroups.Services;
using Humans.Workgroups.ViewComponents;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using NodaTime;
using NSubstitute;
using System.Security.Claims;

namespace Humans.Workgroups.Tests.ViewComponents;

public sealed class MyWorkgroupsViewComponentTests
{
    public enum MemberSurface
    {
        Dashboard,
        Tasks
    }

    [HumansTheory]
    [Xunit.InlineData(MemberSurface.Dashboard, AccountScenario.Merged)]
    [Xunit.InlineData(MemberSurface.Dashboard, AccountScenario.Missing)]
    [Xunit.InlineData(MemberSurface.Tasks, AccountScenario.Merged)]
    [Xunit.InlineData(MemberSurface.Tasks, AccountScenario.Missing)]
    public async Task MemberSurfaces_ResolveTheAccountBeforeLoadingWorkgroups(MemberSurface surface, AccountScenario account)
    {
        var cookieId = Guid.NewGuid();
        var survivorId = Guid.NewGuid();
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(cookieId, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            return new ValueTask<UserInfo?>(account == AccountScenario.Missing
                ? null : UserInfo.Create(new User { Id = survivorId }, [], [], null));
        });
        var joined = Instant.FromUtc(2026, 1, 1, 0, 0);
        var group = new WorkgroupInfo(Guid.NewGuid(), "group", "Group", "Purpose", "Report",
            WorkgroupDeliverableKind.Report, WorkgroupAudience.Board, null, WorkgroupStatus.Active,
            null, null, null, null, joined, joined, null,
            [new WorkgroupMemberInfo(survivorId, WorkgroupMemberRole.Coordinator, joined, null),
                new WorkgroupMemberInfo(Guid.NewGuid(), WorkgroupMemberRole.Member, joined, null, true)],
            [], [], [], null, null, null);
        var workgroups = Substitute.For<IWorkgroupService>();
        workgroups.GetForMemberAsync(survivorId).Returns(new[] { group });
        var localizer = Substitute.For<IStringLocalizer<WorkgroupsResource>>().AddFormatting();
        localizer[Arg.Any<string>()].Returns(call => new LocalizedString(call.Arg<string>(), call.Arg<string>()));
        using var services = new ServiceCollection().AddSingleton(users).AddSingleton(workgroups)
            .AddSingleton<IClock>(SystemClock.Instance).AddSingleton(localizer)
            .AddSingleton<ICurrentUserContext>(new FakeCurrentUserContext().AsUser(cookieId)).BuildServiceProvider();
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, cookieId.ToString())], "test"));
        async Task ReadAsync()
        {
            if (surface == MemberSurface.Tasks)
            {
                var tasks = (await ((ISectionThingsToDo)new Section()).EntriesAsync(services)).ToList();
                if (account == AccountScenario.Merged)
                    tasks.Should().Contain(entry => entry.Key == $"workgroup-requests-{group.Id}");
                else tasks.Should().BeEmpty();
            }
            else
            {
                var component = ActivatorUtilities.CreateInstance<MyWorkgroupsViewComponent>(services);
                component.ViewComponentContext = new ViewComponentContext
                {
                    ViewContext = new ViewContext { HttpContext = new DefaultHttpContext { User = principal } }
                };
                var result = await component.InvokeAsync();
                if (account == AccountScenario.Merged)
                {
                    var model = result.Should().BeOfType<ViewViewComponentResult>().Subject.ViewData!.Model
                        .Should().BeOfType<MyWorkgroupsViewModel>().Subject;
                    model.Mine.Should().ContainSingle().Which.Id.Should().Be(group.Id);
                }
                else result.Should().BeOfType<ContentViewComponentResult>().Which.Content.Should().BeEmpty();
            }
        }
        await ReadAsync();
        if (account != AccountScenario.Merged) workgroups.ReceivedCalls().Should().BeEmpty();
    }

}
