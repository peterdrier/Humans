using AwesomeAssertions;
using Humans.Auth.Contracts;
using Humans.Workgroups.Domain;
using Humans.Workgroups.Services;
using Humans.Workgroups.Services.Contributors;
using Humans.Workgroups.Tests.Infrastructure;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Humans.Workgroups.Tests.Services.Contributors;

public sealed class WorkgroupProblemsTests : WorkgroupsTestHarness
{
    [HumansFact]
    public async Task GetProblems_BoardOnly_SkipsRegister()
    {
        var viewer = SeedUser();
        Caller.AsUser(viewer);
        Roles.IsUserAdminAsync(viewer, default).Returns(false);
        Roles.IsUserBoardMemberAsync(viewer, default).Returns(true);
        var read = Substitute.For<IWorkgroupService>();
        read.GetRegisterAsync(default).ThrowsAsync(new IOException("Restricted"));
        (await new WorkgroupProblems(Caller, Roles, read).GetProblemsAsync(default)).Should().BeEmpty();
        await read.DidNotReceive().GetRegisterAsync(default);
    }

    [HumansFact]
    public async Task GetProblems_UnrelatedOperator_SkipsRegister()
    {
        var viewer = SeedUser();
        Caller.AsUser(viewer);
        Roles.IsUserAdminAsync(viewer, default).Returns(false);
        var read = Substitute.For<IWorkgroupService>();
        (await new WorkgroupProblems(Caller, Roles, read).GetProblemsAsync(default)).Should().BeEmpty();
        await read.DidNotReceive().GetRegisterAsync(default);
    }

    [HumansFact]
    public async Task GetProblems_Anonymous_SkipsAuthorization()
    {
        var read = Substitute.For<IWorkgroupService>();
        var roles = Substitute.For<ISystemRoleService>();
        (await new WorkgroupProblems(Caller, roles, read).GetProblemsAsync(default)).Should().BeEmpty();
        roles.ReceivedCalls().Should().BeEmpty();
        read.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetProblems_System_SkipsAuthorization()
    {
        Caller.AsSystem("Job");
        var read = Substitute.For<IWorkgroupService>();
        var roles = Substitute.For<ISystemRoleService>();
        (await new WorkgroupProblems(Caller, roles, read).GetProblemsAsync(default)).Should().BeEmpty();
        roles.ReceivedCalls().Should().BeEmpty();
        read.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetProblems_EligibleReadFails_Propagates()
    {
        Caller.AsUser(SeedUser());
        var read = Substitute.For<IWorkgroupService>();
        read.GetRegisterAsync(default).ThrowsAsync(new IOException("Unavailable"));
        var act = () => new WorkgroupProblems(Caller, Roles, read).GetProblemsAsync(default);
        await act.Should().ThrowAsync<IOException>().WithMessage("Unavailable");
    }

    [HumansFact]
    public async Task GetProblems_AlreadyEmptyGroup_OffersReview()
    {
        var group = await SeedWorkgroupAsync();
        group.Members.Single().LeftAt = Clock.GetCurrentInstant();
        await Db.SaveChangesAsync();
        Caller.AsUser(SeedUser());
        var contributor = new WorkgroupProblems(Caller, Roles, NewService());
        var problem = (await contributor.GetProblemsAsync(default)).Should().ContainSingle().Subject;
        problem.ActionLabel.Should().Be("Review group");
        problem.Description.Should().Be($"{group.Name} has no coordinator.");
    }

    [HumansFact]
    public async Task GetProblems_CoordinatorAppointed_ClearsProblem()
    {
        var group = await SeedWorkgroupAsync();
        var member = group.Members.Single();
        member.Role = WorkgroupMemberRole.Member;
        await Db.SaveChangesAsync();
        Caller.AsUser(SeedUser());
        var service = NewService();
        var contributor = new WorkgroupProblems(Caller, Roles, service);
        (await contributor.GetProblemsAsync(default)).Should().ContainSingle().Which.ActionLabel.Should().Be("Set coordinators");
        (await service.AppointCoordinatorsAsync(group.Id, [member.UserId])).Refusal.Should().BeNull();
        (await contributor.GetProblemsAsync(default)).Should().BeEmpty();
        AuditLog.ReceivedCalls().Should().NotBeEmpty();
    }

    [HumansFact]
    public async Task GetProblems_GroupClosed_ClearsProblem()
    {
        var group = await SeedWorkgroupAsync();
        group.Members.Single().Role = WorkgroupMemberRole.Member;
        await Db.SaveChangesAsync();
        Caller.AsUser(SeedUser());
        var service = NewService();
        var contributor = new WorkgroupProblems(Caller, Roles, service);
        (await contributor.GetProblemsAsync(default)).Should().ContainSingle();
        (await service.CloseAsync(group.Id, "Finished")).Refusal.Should().BeNull();
        (await contributor.GetProblemsAsync(default)).Should().BeEmpty();
    }
}
