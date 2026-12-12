using AwesomeAssertions;
using Humans.Workgroups.Domain;
using Humans.Workgroups.Services;
using Humans.Workgroups.Services.Contributors;
using Humans.Workgroups.Tests.Infrastructure;
using Microsoft.Extensions.Localization;
using NodaTime;
using NSubstitute;

namespace Humans.Workgroups.Tests.Services.Contributors;

public sealed class WorkgroupNotificationMetersTests : WorkgroupsTestHarness
{
    [HumansFact]
    public async Task GetMeters_OverdueRegistration_RaisesPriority()
    {
        var board = SeedUser();
        Roles.IsUserBoardMemberAsync(board, default).Returns(true);
        var group = await SeedWorkgroupAsync(status: WorkgroupStatus.Referred,
            appliedAt: Clock.GetCurrentInstant() - Duration.FromDays(13));
        var meters = NewMeters();
        var initial = (await meters.GetMetersAsync(board)).Should().ContainSingle().Subject;
        initial.ActionUrl.Should().Be("/Workgroups/Admin");
        Clock.Advance(Duration.FromDays(1));
        (await meters.GetMetersAsync(board)).Should().ContainSingle().Which.Priority.Should().BeGreaterThan(initial.Priority);
        Caller.AsUser(board);
        (await NewService().RefuseAsync(group.Id, "No longer required")).Refusal.Should().BeNull();
        (await meters.GetMetersAsync(board)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetMeters_DeliveredDocument_LeavesOnDecision()
    {
        var board = SeedUser();
        Roles.IsUserBoardMemberAsync(board, default).Returns(true);
        var group = await SeedWorkgroupAsync();
        var document = await AddDocumentAsync(group.Id, WorkgroupDocumentStatus.Delivered,
            deliveredAt: Clock.GetCurrentInstant() - Duration.FromDays(61));
        var meters = NewMeters();
        (await meters.GetMetersAsync(board)).Should().ContainSingle().Which.Priority.Should().Be(10);
        Caller.AsUser(board);
        (await NewService().RecordDispositionAsync(document.Id, WorkgroupDisposition.Accepted, "Agreed")).Refusal.Should().BeNull();
        (await meters.GetMetersAsync(board)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetMeters_Coordinator_SeesRequests()
    {
        var group = await SeedWorkgroupAsync();
        var coordinator = group.Members.Single().UserId;
        var requester = SeedUser();
        Caller.AsUser(requester);
        var service = NewService();
        (await service.JoinAsync(group.Id)).Refusal.Should().BeNull();
        var meters = NewMeters();
        (await meters.GetMetersAsync(coordinator)).Should().ContainSingle().Which.Count.Should().Be(1);
        (await meters.GetMetersAsync(requester)).Should().BeEmpty();
        Notifications.ReceivedCalls().Should().BeEmpty();
        Caller.AsUser(coordinator);
        (await service.ApproveMemberAsync(group.Id, requester)).Refusal.Should().BeNull();
        (await meters.GetMetersAsync(coordinator)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetMeters_DueUpdate_LeavesAfterUpdate()
    {
        var group = await SeedWorkgroupAsync(registeredAt: Clock.GetCurrentInstant() - Duration.FromDays(30));
        var coordinator = group.Members.Single().UserId;
        var meters = NewMeters();
        (await meters.GetMetersAsync(coordinator)).Should().ContainSingle().Which.Count.Should().Be(1);
        Caller.AsUser(coordinator);
        (await NewService().AddLogEntryAsync(group.Id, new WorkgroupLogEntrySave(WorkgroupLogKind.Update,
            Clock.GetCurrentInstant().InUtc().Date, "Progress", "Updated"))).Refusal.Should().BeNull();
        (await meters.GetMetersAsync(coordinator)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetMeters_BoardRoleLost_RemovesQueue()
    {
        var viewer = SeedUser();
        await SeedWorkgroupAsync(status: WorkgroupStatus.Applied);
        Roles.IsUserBoardMemberAsync(viewer, default).Returns(true);
        var meters = NewMeters();
        (await meters.GetMetersAsync(viewer)).Should().ContainSingle();
        Roles.IsUserBoardMemberAsync(viewer, default).Returns(false);
        (await meters.GetMetersAsync(viewer)).Should().BeEmpty();
    }

    private WorkgroupNotificationMeters NewMeters()
    {
        var localizer = Substitute.For<IStringLocalizer<WorkgroupsResource>>();
        localizer[Arg.Any<string>()].Returns(c => new LocalizedString(c.Arg<string>(), c.Arg<string>()));
        return new(NewService(), Roles, localizer.AddFormatting(), Clock);
    }
}
