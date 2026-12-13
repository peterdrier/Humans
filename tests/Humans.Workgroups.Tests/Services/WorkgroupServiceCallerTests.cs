using AwesomeAssertions;
using Humans.Base.Authorization;
using Humans.Workgroups.Domain;
using Humans.Workgroups.Tests.Infrastructure;
using NSubstitute;
using Xunit;

namespace Humans.Workgroups.Tests.Services;

/// <summary>The service reads its caller: who may run the lifecycle, member work and membership decisions.</summary>
public sealed class WorkgroupServiceCallerTests : WorkgroupsTestHarness
{
    public WorkgroupServiceCallerTests()
    {
        Roles.IsUserAdminAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(false);
    }

    [HumansTheory]
    [InlineData("nobody")]
    [InlineData("system")]
    [InlineData("member")]
    public async Task RegisterAsync_NotBoardOrAdmin_Throws(string caller)
    {
        var group = await SeedWorkgroupAsync(WorkgroupStatus.Applied);
        SetCaller(caller, group.Members.Single().UserId);

        var act = () => NewService().RegisterAsync(group.Id);

        await act.Should().ThrowAsync<AccessDeniedException>();
    }

    [HumansFact]
    public async Task RegisterAsync_Board_Registers()
    {
        var group = await SeedWorkgroupAsync(WorkgroupStatus.Applied);
        var board = SeedUser("Board member");
        Roles.IsUserBoardMemberAsync(board, Arg.Any<CancellationToken>()).Returns(true);

        var result = await NewService().As(Caller, board).RegisterAsync(group.Id);

        result.Refusal.Should().BeNull();
    }

    [HumansFact]
    public async Task MarkDoneAsync_NotMember_Throws()
    {
        var group = await SeedWorkgroupAsync();

        var act = () => NewService().As(Caller, SeedUser("Outsider"))
            .MarkDoneAsync(group.Id, WorkgroupDormantReason.Delivered);

        await act.Should().ThrowAsync<AccessDeniedException>();
    }

    [HumansFact]
    public async Task PublishDocument_PendingMember_Throws()
    {
        var group = await SeedWorkgroupAsync();
        var requester = SeedUser("Requester");
        await AddMemberAsync(group.Id, requester, isPending: true);
        var document = await AddDocumentAsync(group.Id, body: "Ready to publish");

        var act = () => NewService().As(Caller, requester).PublishDocumentAsync(document.Id);

        await act.Should().ThrowAsync<AccessDeniedException>();
    }

    [HumansFact]
    public async Task ApproveMemberAsync_PlainMember_Throws()
    {
        var group = await SeedWorkgroupAsync();
        var member = SeedUser("Member");
        await AddMemberAsync(group.Id, member);
        var requester = SeedUser("Requester");
        await AddMemberAsync(group.Id, requester, isPending: true);

        var act = () => NewService().As(Caller, member).ApproveMemberAsync(group.Id, requester);

        await act.Should().ThrowAsync<AccessDeniedException>();
    }

    [HumansFact]
    public async Task ApproveMemberAsync_Coordinator_Approves()
    {
        var coordinator = SeedUser("Coordinator");
        var group = await SeedWorkgroupAsync(coordinatorUserId: coordinator);
        var requester = SeedUser("Requester");
        await AddMemberAsync(group.Id, requester, isPending: true);

        var result = await NewService().As(Caller, coordinator).ApproveMemberAsync(group.Id, requester);

        result.Refusal.Should().BeNull();
    }

    [HumansFact]
    public async Task JoinAsync_Nobody_Throws()
    {
        var group = await SeedWorkgroupAsync();

        var act = () => NewService().As(Caller, null).JoinAsync(group.Id);

        await act.Should().ThrowAsync<AccessDeniedException>();
    }

    private void SetCaller(string caller, Guid member)
    {
        switch (caller)
        {
            case "nobody": Caller.AsNobody(); break;
            case "system": Caller.AsSystem("test job"); break;
            default: Caller.AsUser(member); break;
        }
    }
}
