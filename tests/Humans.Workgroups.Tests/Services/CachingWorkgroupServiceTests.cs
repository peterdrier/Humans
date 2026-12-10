using Xunit;
using AwesomeAssertions;
using Humans.Base.Authorization;
using Humans.Permissions.Contracts;
using Humans.Surveys.Contracts;
using Humans.Workgroups.Domain;
using Humans.Workgroups.Services;
using NodaTime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Humans.Workgroups.Tests.Services;

public sealed class CachingWorkgroupServiceTests
{

    private readonly IWorkgroupService _inner = Substitute.For<IWorkgroupService>();
    private readonly CachingWorkgroupService _service;

    public CachingWorkgroupServiceTests()
    {
        IReadOnlyList<WorkgroupInfo> register = [];
        _inner.GetRegisterAsync(Arg.Any<CancellationToken>()).Returns(register);

        var services = new ServiceCollection();
        services.AddKeyedScoped<IWorkgroupService>(
            CachingWorkgroupService.InnerServiceKey,
            (_, _) => _inner);
        var provider = services.BuildServiceProvider();

        _service = new CachingWorkgroupService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<CachingWorkgroupService>.Instance);
    }

    [HumansFact]
    public async Task GetRegister_SecondRead_IsServedFromCache()
    {
        var first = await _service.GetRegisterAsync();
        var second = await _service.GetRegisterAsync();

        second.Should().BeSameAs(first);
        await _inner.Received(1).GetRegisterAsync(Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetRegister_LoadStartedBeforeWrite_DoesNotRepopulateCache(bool returnsId)
    {
        var pending = new TaskCompletionSource<IReadOnlyList<WorkgroupInfo>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _inner.GetRegisterAsync().Returns(pending.Task, Task.FromResult<IReadOnlyList<WorkgroupInfo>>([]));
        var read = _service.GetRegisterAsync();

        if (returnsId)
            await _service.AddCommentAsync(Guid.NewGuid(), Guid.NewGuid(), "Clarification", "Comment");
        else
            await _service.JoinAsync(Guid.NewGuid(), Guid.NewGuid());

        pending.SetResult([]);
        await read;
        await _service.GetRegisterAsync();

        await _inner.Received(2).GetRegisterAsync();
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Join_Forwarded_ClearsRegisterCache(bool refused)
    {
        var workgroupId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var expected = new WorkgroupMutationResult(refused ? new(WorkgroupErrorKeys.AlreadyAMember) : null);
        _inner.JoinAsync(workgroupId, userId).Returns(expected);
        await _service.GetRegisterAsync();

        (await _service.JoinAsync(workgroupId, userId)).Should().BeSameAs(expected);
        await _service.GetRegisterAsync();

        await _inner.Received(1).JoinAsync(workgroupId, userId, Arg.Any<CancellationToken>());
        await _inner.Received(2).GetRegisterAsync(Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Join_WhenInnerThrows_StillClearsTheRegisterCache()
    {
        _inner.JoinAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<WorkgroupMutationResult>(new InvalidOperationException("write failed")));
        await _service.GetRegisterAsync();

        var act = () => _service.JoinAsync(Guid.NewGuid(), Guid.NewGuid());

        await act.Should().ThrowAsync<InvalidOperationException>();
        await _service.GetRegisterAsync();
        await _inner.Received(2).GetRegisterAsync(Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GetOwners_UnregisteredGroups_AreLeftOut()
    {
        var active = Group(WorkgroupStatus.Active);
        var dormant = Group(WorkgroupStatus.Dormant);
        Register(active, dormant, Group(WorkgroupStatus.Applied), Group(WorkgroupStatus.Refused));

        var owners = await _service.GetOwnersAsync();

        owners.Select(o => o.Id).Should().BeEquivalentTo([active.Id, dormant.Id]);
    }

    [HumansFact]
    public async Task GetHoldings_CurrentMembers_RunSurveys()
    {
        var coordinator = Guid.NewGuid();
        var member = Guid.NewGuid();
        var joined = Instant.FromUtc(2026, 1, 1, 0, 0);
        var group = Group(WorkgroupStatus.Active,
            new WorkgroupMemberInfo(coordinator, WorkgroupMemberRole.Coordinator, joined, null),
            new WorkgroupMemberInfo(member, WorkgroupMemberRole.Member, joined, null),
            new WorkgroupMemberInfo(Guid.NewGuid(), WorkgroupMemberRole.Member, joined, joined),
            new WorkgroupMemberInfo(Guid.NewGuid(), WorkgroupMemberRole.Member, joined, null, IsPending: true));
        Register(group);

        var holdings = await _service.GetHoldingsAsync();

        holdings.Select(h => (h.UserId, h.IsCoordinator)).Should().BeEquivalentTo([(coordinator, true), (member, false)]);
        holdings.Should().AllSatisfy(h =>
        {
            h.Owner.Should().Be(new Owner(SurveysPermissions.WorkgroupKind, group.Id));
            h.Keys.Should().Equal(SurveysPermissions.Run);
        });
    }

    [HumansFact]
    public void OwnerKind_MatchesSurveysKind()
    {
        // Surveys can't reference Workgroups (the arrow points the other way), so it spells the kind itself.
        ((IOwnerKind)_service).Kind.Should().Be(SurveysPermissions.WorkgroupKind);
    }

    private void Register(params WorkgroupInfo[] groups) =>
        _inner.GetRegisterAsync(Arg.Any<CancellationToken>()).Returns(groups);

    private static WorkgroupInfo Group(WorkgroupStatus status, params WorkgroupMemberInfo[] members)
    {
        var at = Instant.FromUtc(2026, 1, 1, 0, 0);
        return new WorkgroupInfo(Guid.NewGuid(), "group", "Group", "Purpose", "Report",
            WorkgroupDeliverableKind.Report, WorkgroupAudience.Board, null, status,
            null, null, null, null, at, at, null, members, [], [], [], null, null, null);
    }
}
