using AwesomeAssertions;
using Humans.Base.Authorization;
using Humans.Base.Interfaces;
using Humans.Permissions.Contracts;
using Humans.Tasks.Contracts;
using Humans.Teams.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NSubstitute;
using static Humans.Tasks.Tests.TaskTestKit;

namespace Humans.Tasks.Tests;

/// <summary>The waiting-requests entries on Home, for whoever holds <c>Tasks.Manage</c>.</summary>
public sealed class TasksThingsToDoTests
{
    [HumansFact]
    public async Task GetMeters_Manager_SeesPendingRequests()
    {
        var task = await RequestAsync(Production, "Bar");
        _kit.SignIn(_manager, [Production]);
        var meter = (await _kit.Service.GetMetersAsync(_manager)).Should().ContainSingle().Subject;
        meter.ActionUrl.Should().Be($"/Tasks/{task}");
        meter.Count.Should().Be(1);
        meter.PromptKeys.Should().BeEmpty();
        await _kit.Service.DeclineRequestAsync(task, _sam, null);
        (await _kit.Service.GetMetersAsync(_manager)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetMeters_ManagerRemoved_LosesWork()
    {
        await RequestAsync(Production, "Bar");
        _kit.SignIn(_manager, [Production]);
        (await _kit.Service.GetMetersAsync(_manager)).Should().ContainSingle();
        _kit.SignIn(_manager, []);
        (await _kit.Service.GetMetersAsync(_manager)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetMeters_InactiveManager_GetsNoWork()
    {
        await RequestAsync(Production, "Bar");
        _kit.SignIn(_manager, [Production]);
        _kit.State = Humans.Users.Contracts.UserState.Suspended;
        (await _kit.Service.GetMetersAsync(_manager)).Should().BeEmpty();
    }

    private readonly TaskTestKit _kit = new();
    private readonly IPermissionService _permissions = Substitute.For<IPermissionService>();
    private readonly Guid _manager = Guid.NewGuid();
    private readonly Guid _sam = Guid.NewGuid();

    private async Task<IReadOnlyList<ThingsToDoEntry>> EntriesAsync(Guid? userId, params Guid[] managedTeams)
    {
        _permissions.GetOwnersAsync(TasksPermissions.Manage, Arg.Any<CancellationToken>())
            .Returns(managedTeams.Select(t => new Owner(TeamOwner.Kind, t)).ToList());
        if (userId is { } signedIn)
            _kit.SignIn(signedIn, managedTeams);
        using var services = new ServiceCollection()
            .AddSingleton(_permissions)
            .AddSingleton<Services.ITaskService>(_kit.Service)
            .AddSingleton<IStringLocalizer<TasksResource>>(new ResourceLocalizer())
            .AddSingleton<ICurrentUserContext>(userId is { } id
                ? new FakeCurrentUserContext().AsUser(id)
                : new FakeCurrentUserContext().AsNobody())
            .BuildServiceProvider();

        return (await ((ISectionThingsToDo)new Section()).EntriesAsync(services)).ToList();
    }

    private async Task<Guid> RequestAsync(Guid team, string title, bool hidden = false)
    {
        var task = await _kit.CreateAsync(Input(team: team, title: title, slots: 2, needsApproval: true, hidden: hidden));
        await _kit.Service.ClaimAsync(task.Id, _sam);
        return task.Id;
    }

    [HumansFact]
    public async Task Manager_SeesTheirTeamsRequests()
    {
        await RequestAsync(Production, "Bar");
        var second = await RequestAsync(Production, "Stage");
        await _kit.Service.ClaimAsync(second, Guid.NewGuid());

        var entry = (await EntriesAsync(_manager, Production)).Should().ContainSingle().Subject;

        entry.Key.Should().Be($"tasks-requests-{Production}");
        entry.RawHref.Should().Be("/Tasks/Team/production");
        entry.Description.Should().Contain("Production").And.Contain("3");
        entry.Text.Should().Be("Task requests waiting");
        entry.ActionText.Should().NotBeNullOrEmpty();
    }

    [HumansFact]
    public async Task AManager_DoesNotSeeAnotherTeamsRequests()
    {
        await RequestAsync(Art, "Mural");

        (await EntriesAsync(_manager, Production)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task Admins_SeeEveryTeamsRequests()
    {
        await RequestAsync(Production, "Bar");
        await RequestAsync(Art, "Mural");

        var entries = await EntriesAsync(_manager, Production, Art, HiddenTeam, Everyone);

        entries.Select(e => e.Key).Should().BeEquivalentTo($"tasks-requests-{Production}", $"tasks-requests-{Art}");
    }

    [HumansFact]
    public async Task NonManager_SeesNothing()
    {
        await RequestAsync(Production, "Bar");

        (await EntriesAsync(_manager)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task SignedOutCaller_SeesNothing()
    {
        await RequestAsync(Production, "Bar");

        (await EntriesAsync(userId: null, Production)).Should().BeEmpty();
        await _permissions.DidNotReceiveWithAnyArgs().GetOwnersAsync(default!, default);
    }

    [HumansFact]
    public async Task ThePersonWhoAsked_SeesNothing_ForTheirOwnRequest()
    {
        await RequestAsync(Production, "Bar");

        (await EntriesAsync(_sam)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task NothingShows_OnceEveryRequestIsAnswered()
    {
        var task = await RequestAsync(Production, "Bar");
        (await EntriesAsync(_manager, Production)).Should().ContainSingle();

        await _kit.Service.DeclineRequestAsync(task, _sam, null, _manager);

        (await EntriesAsync(_manager, Production)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task Requests_OnDoneTask_StillCounted()
    {
        var done = await RequestAsync(Production, "Old");
        await _kit.SetStatusAsync(done, Domain.TaskItemStatus.Done);

        (await EntriesAsync(_manager, Production)).Should().ContainSingle();
    }

    [HumansFact]
    public async Task RequestsOnAHiddenTask_ShowToItsManagers()
    {
        await RequestAsync(Production, "Quiet one", hidden: true);

        (await EntriesAsync(_manager, Production)).Should().ContainSingle();
    }

    [HumansFact]
    public async Task ConfirmedPeople_AreNotCountedAsWaiting()
    {
        var task = await _kit.CreateAsync(Input(team: Production, slots: 2));
        await _kit.Service.ClaimAsync(task.Id, _sam);

        (await EntriesAsync(_manager, Production)).Should().BeEmpty();
    }
}
