using AwesomeAssertions;
using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Tasks.Contracts;
using Humans.Tasks.Domain;
using Humans.Tasks.Services;
using Humans.Teams.Contracts;
using NSubstitute;
using Xunit;
using static Humans.Tasks.Tests.TaskTestKit;

namespace Humans.Tasks.Tests;

/// <summary>
/// The service decides who may write, from the caller: every write, as anonymous, a member, a manager of another team,
/// an admin and the system. Rules past the permission check are <see cref="TaskServiceTests"/>' job.
/// </summary>
public sealed class TaskCallerTests
{
    public enum Who { Anonymous, Member, ManagerOfArt, Admin, TasksAdmin, System }

    private readonly TaskTestKit _kit = new();
    private readonly Guid _me = Guid.NewGuid();
    private readonly Guid _asker = Guid.NewGuid();

    /// <summary>One write on a Production task that waits on an Art task and has a request from someone else.</summary>
    internal delegate Task Write(ITaskService tasks, TaskInfo task, TaskInfo other, Guid asker);

    private static readonly Dictionary<string, Write> ManagerWrites = new(StringComparer.Ordinal)
    {
        ["Create"] = (s, _, _, _) => s.CreateAsync(Input(Production)),
        ["Update"] = (s, t, _, _) => s.UpdateAsync(t.Id, Input(Production, title: "Renamed")),
        ["Move"] = (s, t, _, _) => s.UpdateAsync(t.Id, Input(Art)),
        ["Cancel"] = (s, t, _, _) => s.SetStatusAsync(t.Id, TaskItemStatus.Cancelled, null),
        ["Delete"] = (s, t, _, _) => s.DeleteAsync(t.Id),
        ["Assign"] = (s, t, _, _) => s.AssignAsync(t.Id, Guid.NewGuid()),
        ["Unassign"] = (s, t, _, a) => s.UnassignAsync(t.Id, a),
        ["AddDependency"] = (s, t, o, _) => s.AddDependencyAsync(t.Id, o.Id),
        ["RemoveDependency"] = (s, t, o, _) => s.RemoveDependencyAsync(t.Id, o.Id),
        ["Approve"] = (s, t, _, a) => s.ApproveRequestAsync(t.Id, a),
        ["Decline"] = (s, t, _, a) => s.DeclineRequestAsync(t.Id, a, null),
        ["BulkLoad"] = (s, _, _, _) => ((ITaskWrite)s).BulkLoadAsync(new BulkLoadRequest([new BulkLoadTask("a", Production, "Dig")])),
    };

    private static readonly Dictionary<string, Write> OwnPlaceWrites = new(StringComparer.Ordinal)
    {
        ["Claim"] = (s, t, _, _) => s.ClaimAsync(t.Id),
        ["Release"] = (s, t, _, _) => s.ReleaseAsync(t.Id),
        ["Withdraw"] = (s, t, _, _) => s.WithdrawRequestAsync(t.Id),
    };

    public static TheoryData<Who, string> ManagerWriteCases(params Who[] callers) =>
        [.. callers.SelectMany(who => ManagerWrites.Keys.Select(write => (who, write)))];

    public static TheoryData<Who, string> NonManagers =>
        ManagerWriteCases(Who.Anonymous, Who.Member, Who.ManagerOfArt, Who.System);

    public static TheoryData<Who, string> Admins => ManagerWriteCases(Who.Admin);

    [HumansTheory]
    [MemberData(nameof(NonManagers))]
    public async Task ManagerWrite_NotManagingTheTeam_Denied(Who who, string write)
    {
        var (task, other) = await SetUpAsync();
        As(who);

        var act = () => ManagerWrites[write](_kit.Service, task, other, _asker);

        await act.Should().ThrowAsync<AccessDeniedException>();
        await _kit.Audit.DidNotReceiveWithAnyArgs().LogAsync(default!, default!, default, default!, default(Guid), default, default);
    }

    [HumansTheory]
    [MemberData(nameof(Admins))]
    public async Task ManagerWrite_Admin_Allowed(Who who, string write)
    {
        var (task, other) = await SetUpAsync();
        As(who);

        var act = () => ManagerWrites[write](_kit.Service, task, other, _asker);

        await act.Should().NotThrowAsync();
    }

    [HumansTheory]
    [InlineData(Who.Anonymous, "Claim")]
    [InlineData(Who.Anonymous, "Release")]
    [InlineData(Who.Anonymous, "Withdraw")]
    [InlineData(Who.System, "Claim")]
    [InlineData(Who.System, "Release")]
    [InlineData(Who.System, "Withdraw")]
    public async Task OwnPlaceWrite_NobodySignedIn_Denied(Who who, string write)
    {
        var (task, other) = await SetUpAsync();
        As(who);

        var act = () => OwnPlaceWrites[write](_kit.Service, task, other, _asker);

        await act.Should().ThrowAsync<AccessDeniedException>();
    }

    [HumansTheory]
    [InlineData(Who.Member)]
    [InlineData(Who.ManagerOfArt)]
    [InlineData(Who.Admin)]
    public async Task Claim_AnySignedInPerson_TakesThePlaceAsThemselves(Who who)
    {
        var (task, _) = await SetUpAsync();
        As(who);

        (await _kit.Service.ClaimAsync(task.Id)).Succeeded.Should().BeTrue();

        (await _kit.Service.GetTaskAsync(task.Id))!.Assignments.Should().Contain(a => a.UserId == _me && a.IsConfirmed);
    }

    [HumansFact]
    public async Task SetStatus_ConfirmedPerson_MayFinishNotCancel()
    {
        var (task, other) = await SetUpAsync();
        (await _kit.Service.AssignAsync(task.Id, _me, _kit.Actor)).Succeeded.Should().BeTrue();
        As(Who.Member);

        (await _kit.Service.SetStatusAsync(task.Id, TaskItemStatus.Done, null)).Succeeded.Should().BeTrue();
        var cancel = () => ManagerWrites["Cancel"](_kit.Service, task, other, _asker);
        await cancel.Should().ThrowAsync<AccessDeniedException>();
    }

    [HumansTheory]
    [InlineData(Who.Anonymous, false)]
    [InlineData(Who.Member, false)]
    [InlineData(Who.ManagerOfArt, false)]
    [InlineData(Who.Admin, true)]
    [InlineData(Who.TasksAdmin, true)]
    [InlineData(Who.System, true)]
    public async Task Reads_HiddenTask_ShownOnlyToThoseWhoMaySee(Who who, bool sees)
    {
        var hidden = await _kit.CreateAsync(Input(Production, hidden: true));
        var open = await _kit.CreateAsync(Input(Production));
        As(who);

        (await _kit.Service.GetTasksAsync()).Select(t => t.Id).Should().Contain(open.Id);
        (await _kit.Service.GetTasksAsync()).Any(t => t.Id == hidden.Id).Should().Be(sees);
        (await _kit.Service.GetTaskAsync(hidden.Id) is not null).Should().Be(sees);
    }

    [HumansFact]
    public async Task Reads_HiddenTask_ShownToSomeoneOnIt()
    {
        var hidden = await _kit.CreateAsync(Input(Production, hidden: true));
        (await _kit.Service.AssignAsync(hidden.Id, _me, _kit.Actor)).Succeeded.Should().BeTrue();
        As(Who.Member);

        (await _kit.Service.GetTaskAsync(hidden.Id)).Should().NotBeNull();
    }

    [HumansFact]
    public async Task Claim_HiddenTaskNotSeen_Refused()
    {
        var hidden = await _kit.CreateAsync(Input(Production, hidden: true));
        As(Who.Member);

        (await _kit.Service.ClaimAsync(hidden.Id)).Refusal.Should().Be("Tasks_Refusal_NoTask");
    }

    private async Task<(TaskInfo Task, TaskInfo Other)> SetUpAsync()
    {
        var task = await _kit.CreateAsync(Input(Production, slots: 3));
        var other = await _kit.CreateAsync(Input(Art));
        (await _kit.Service.AddDependencyAsync(task.Id, other.Id, _kit.Actor)).Succeeded.Should().BeTrue();
        (await _kit.Service.AssignAsync(task.Id, _asker, _kit.Actor)).Succeeded.Should().BeTrue();
        _kit.Audit.ClearReceivedCalls();
        return (task, other);
    }

    private void As(Who who)
    {
        IReadOnlyList<Guid> manages = who switch
        {
            Who.ManagerOfArt => [Art],
            Who.Admin => [Production, Art, HiddenTeam, Everyone, Retired],
            _ => [],
        };
        _kit.Permissions.GetOwnersAsync(TasksPermissions.Manage, Arg.Any<CancellationToken>())
            .Returns([.. manages.Select(TeamOwner.Of)]);
        if (who == Who.TasksAdmin)
            _kit.SystemRoles.GetActiveForUserAsync(_me, Arg.Any<CancellationToken>())
                .Returns([new SystemRoleSnapshot(TasksSystemRoles.TasksAdmin, null)]);
        _ = who switch
        {
            Who.Anonymous => _kit.Caller.AsNobody(),
            Who.System => _kit.Caller.AsSystem("TestJob"),
            _ => _kit.Caller.AsUser(_me),
        };
    }
}
