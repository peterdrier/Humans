using Xunit;
using AwesomeAssertions;
using Humans.Workgroups.Domain;
using Humans.Workgroups.Services;
using Humans.Workgroups.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using NSubstitute;
using NodaTime;
using Humans.Users.Contracts;
using Humans.Workgroups.Data;

namespace Humans.Workgroups.Tests.Services;

/// <summary>
/// Coordinators (1-2, current members only, the last one needs a replacement), status
/// requests, and the audit trail behind edits that overwrite a row (design §5, §7, §20).
/// </summary>
public sealed class WorkgroupServiceMembershipTests : WorkgroupsTestHarness
{
    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegisterEditOrStatusRequest_FinishesAfterCommittedWrite(bool statusRequest)
    {
        var group = await SeedWorkgroupAsync();
        var actor = group.Members.Single().UserId;
        var people = await Users.GetUserInfosAsync([actor]);
        Users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(c =>
            {
                c.Arg<CancellationToken>().ThrowIfCancellationRequested();
                return new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(people);
            });
        using var cancellation = new CancellationTokenSource();
        var real = new WorkgroupRepository(DbFactory);
        var repository = Substitute.For<IWorkgroupRepository>();
        repository.GetWorkgroupAsync(group.Id, Arg.Any<CancellationToken>())
            .Returns(c => real.GetWorkgroupAsync(group.Id, c.Arg<CancellationToken>()));
        repository.UpdateWorkgroupAsync(Arg.Any<Workgroup>(), Arg.Any<CancellationToken>(),
                Arg.Any<IReadOnlyList<WorkgroupLogEntry>?>(), Arg.Any<IReadOnlyList<WorkgroupMember>?>())
            .Returns(async c =>
            {
                c.Arg<CancellationToken>().Should().Be(cancellation.Token);
                await real.UpdateWorkgroupAsync(c.Arg<Workgroup>(), c.Arg<CancellationToken>(),
                    c.Arg<IReadOnlyList<WorkgroupLogEntry>?>(), c.Arg<IReadOnlyList<WorkgroupMember>?>());
                await cancellation.CancelAsync();
            });
        repository.AddLogEntryAsync(Arg.Any<WorkgroupLogEntry>(), Arg.Any<CancellationToken>())
            .Returns(async c =>
            {
                c.Arg<CancellationToken>().Should().Be(statusRequest ? cancellation.Token : CancellationToken.None);
                await real.AddLogEntryAsync(c.Arg<WorkgroupLogEntry>(), c.Arg<CancellationToken>());
                if (statusRequest) await cancellation.CancelAsync();
            });
        var service = NewService(repository);
        if (statusRequest) await service.As(Caller, actor).RequestStatusAsync(group.Id, "Progress?", cancellation.Token);
        else await service.As(Caller, actor).EditRegisterAsync(group.Id,
            new WorkgroupRegisterEdit(group.Name, group.Purpose, "Changed deliverable",
                group.DeliverableKind, group.Audience, group.TargetDate, group.DiscordChannelUrl), cancellation.Token);

        await using var db = OpenContext();
        (await db.LogEntries.SingleAsync(e => e.WorkgroupId == group.Id)).Kind
            .Should().Be(statusRequest ? WorkgroupLogKind.StatusRequested : WorkgroupLogKind.ScopeChanged);
        if (statusRequest)
            NotificationCalls().Should().ContainSingle().Which.GetArguments()
                .OfType<CancellationToken>().Should().ContainSingle().Which.Should().Be(CancellationToken.None);
        else (await db.Workgroups.FindAsync([group.Id]))!.Deliverable.Should().Be("Changed deliverable");
    }

    [HumansFact]
    public Task Add_LogSaveFailure_LeavesRosterUnchanged() => AssertLogSaveFailureAsync(
        memberJoined: false, pending: false,
        (service, coordinator, member, group) => service.As(Caller, coordinator).AddMemberAsync(group, member));

    [HumansFact]
    public Task Approve_LogSaveFailure_LeavesRosterUnchanged() => AssertLogSaveFailureAsync(
        memberJoined: true, pending: true,
        (service, coordinator, member, group) => service.As(Caller, coordinator).ApproveMemberAsync(group, member));

    [HumansFact]
    public Task Leave_LogSaveFailure_LeavesRosterUnchanged() => AssertLogSaveFailureAsync(
        memberJoined: true, pending: false,
        (service, _, member, group) => service.As(Caller, member).LeaveAsync(group, null));

    [HumansFact]
    public Task Handover_LogSaveFailure_LeavesRosterUnchanged() => AssertLogSaveFailureAsync(
        memberJoined: true, pending: false,
        (service, coordinator, member, group) => service.As(Caller, coordinator).LeaveAsync(group, member));

    [HumansFact]
    public Task SetCoordinators_LogSaveFailure_LeavesRosterUnchanged() => AssertLogSaveFailureAsync(
        memberJoined: true, pending: false,
        (service, coordinator, member, group) => service.As(Caller, coordinator).SetCoordinatorsAsync(group, [member]));

    [HumansFact]
    public Task AppointCoordinators_LogSaveFailure_LeavesRosterUnchanged() => AssertLogSaveFailureAsync(
        memberJoined: true, pending: false,
        (service, coordinator, member, group) => service.As(Caller, coordinator).AppointCoordinatorsAsync(group, [member]));

    private async Task AssertLogSaveFailureAsync(
        bool memberJoined, bool pending, Func<WorkgroupService, Guid, Guid, Guid, Task> write)
    {
        var group = await SeedWorkgroupAsync();
        var coordinator = group.Members.Single().UserId;
        var member = SeedUser("Member");
        if (memberJoined)
            await AddMemberAsync(group.Id, member, isPending: pending);
        await using var beforeDb = OpenContext();
        var before = await beforeDb.Members.AsNoTracking().Where(m => m.WorkgroupId == group.Id)
            .Select(m => new { m.Id, m.UserId, m.Role, m.LeftAt, m.IsPending, m.JoinedAt }).ToListAsync();
        var options = new DbContextOptionsBuilder<WorkgroupsDbContext>(
                (DbContextOptions<WorkgroupsDbContext>)Db.GetService<IDbContextOptions>())
            .AddInterceptors(new FailMembershipLogSave()).Options;
        var service = NewService(new WorkgroupRepository(new TestDbContextFactory<WorkgroupsDbContext>(options)));
        Func<Task> mutate = () => write(service, coordinator, member, group.Id);

        await mutate.Should().ThrowAsync<IOException>();

        await using var afterDb = OpenContext();
        var after = await afterDb.Members.AsNoTracking().Where(m => m.WorkgroupId == group.Id)
            .Select(m => new { m.Id, m.UserId, m.Role, m.LeftAt, m.IsPending, m.JoinedAt }).ToListAsync();
        after.Should().BeEquivalentTo(before);
        (await afterDb.LogEntries.CountAsync()).Should().Be(0);
        AuditLog.ReceivedCalls().Should().BeEmpty();
        NotificationCalls().Should().BeEmpty();
    }

    private sealed class FailMembershipLogSave : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<WorkgroupLogEntry>().Any(e => e.State == EntityState.Added))
                throw new IOException("Membership log persistence failed.");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private enum Outcome { Join, Leave, Handover, Coordinators }

    [HumansFact]
    public Task Join_CommittedWriteFinishesAfterCancellation() => AssertCommittedWriteAsync(
        Outcome.Join, memberJoined: false,
        (service, _, member, group, ct) => service.As(Caller, member).JoinAsync(group, ct));

    [HumansFact]
    public Task Leave_CommittedWriteFinishesAfterCancellation() => AssertCommittedWriteAsync(
        Outcome.Leave, memberJoined: true,
        (service, _, member, group, ct) => service.As(Caller, member).LeaveAsync(group, null, ct: ct));

    [HumansFact]
    public Task Handover_CommittedWriteFinishesAfterCancellation() => AssertCommittedWriteAsync(
        Outcome.Handover, memberJoined: true,
        (service, coordinator, member, group, ct) => service.As(Caller, coordinator).LeaveAsync(group, member, ct: ct));

    [HumansFact]
    public Task SetCoordinators_CommittedWriteFinishesAfterCancellation() => AssertCommittedWriteAsync(
        Outcome.Coordinators, memberJoined: true,
        (service, coordinator, member, group, ct) => service.As(Caller, coordinator).SetCoordinatorsAsync(group, [member], ct: ct));

    [HumansFact]
    public Task AppointCoordinators_CommittedWriteFinishesAfterCancellation() => AssertCommittedWriteAsync(
        Outcome.Coordinators, memberJoined: true,
        (service, coordinator, member, group, ct) => service.As(Caller, coordinator).AppointCoordinatorsAsync(group, [member], ct: ct));

    private async Task AssertCommittedWriteAsync(
        Outcome outcome, bool memberJoined,
        Func<WorkgroupService, Guid, Guid, Guid, CancellationToken, Task> write)
    {
        var group = await SeedWorkgroupAsync();
        var coordinator = group.Members.Single().UserId;
        var member = SeedUser("Member");
        if (memberJoined) await AddMemberAsync(group.Id, member);
        using var cancellation = new CancellationTokenSource();
        var real = new WorkgroupRepository(DbFactory);
        var repository = Substitute.For<IWorkgroupRepository>();
        repository.GetWorkgroupAsync(group.Id, Arg.Any<CancellationToken>())
            .Returns(c => real.GetWorkgroupAsync(group.Id, c.Arg<CancellationToken>()));
        repository.AddMemberAsync(Arg.Any<WorkgroupMember>(), Arg.Any<CancellationToken>(), Arg.Any<IReadOnlyList<WorkgroupLogEntry>?>())
            .Returns(async c =>
            {
                c.Arg<CancellationToken>().Should().Be(cancellation.Token);
                await real.AddMemberAsync(c.Arg<WorkgroupMember>(), c.Arg<CancellationToken>(),
                    c.Arg<IReadOnlyList<WorkgroupLogEntry>?>());
                await cancellation.CancelAsync();
            });
        repository.UpdateMembersAsync(Arg.Any<IReadOnlyList<WorkgroupMember>>(), Arg.Any<CancellationToken>(), Arg.Any<IReadOnlyList<WorkgroupLogEntry>?>())
            .Returns(async c =>
            {
                c.Arg<CancellationToken>().Should().Be(cancellation.Token);
                await real.UpdateMembersAsync(c.Arg<IReadOnlyList<WorkgroupMember>>(), c.Arg<CancellationToken>(),
                    c.Arg<IReadOnlyList<WorkgroupLogEntry>?>());
                await cancellation.CancelAsync();
            });
        repository.AddLogEntryAsync(Arg.Any<WorkgroupLogEntry>(), Arg.Any<CancellationToken>())
            .Returns(c => real.AddLogEntryAsync(c.Arg<WorkgroupLogEntry>(), c.Arg<CancellationToken>()));
        var service = NewService(repository);
        Func<Task> mutate = () => write(service, coordinator, member, group.Id, cancellation.Token);

        await mutate.Should().NotThrowAsync();

        await using var db = OpenContext();
        var entries = await db.LogEntries.Where(e => e.WorkgroupId == group.Id).ToListAsync();
        entries.Should().HaveCount(outcome switch { Outcome.Handover => 2, Outcome.Join => 0, _ => 1 });
        await repository.DidNotReceive().AddLogEntryAsync(Arg.Any<WorkgroupLogEntry>(), cancellation.Token);
        if (outcome == Outcome.Join)
        {
            NotificationCalls().Should().BeEmpty();
            await GoogleSync.DidNotReceive().RequestSyncAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        }
        else if (outcome == Outcome.Coordinators)
        {
            AuditLog.ReceivedCalls().Should().ContainSingle();
            NotificationCalls().Should().ContainSingle().Which.GetArguments()
                .OfType<CancellationToken>().Should().ContainSingle().Which.Should().Be(CancellationToken.None);
            Email.ReceivedCalls().Should().HaveCount(2);
            Email.ReceivedCalls().SelectMany(c => c.GetArguments().OfType<CancellationToken>())
                .Should().OnlyContain(ct => ct == CancellationToken.None);
        }
        else
            await GoogleSync.Received(1).RequestSyncAsync(group.DriveFolderId!, CancellationToken.None);
        if (outcome == Outcome.Handover)
            AuditLog.ReceivedCalls().Should().ContainSingle();
    }

    [HumansFact]
    public Task Leave_NamePreparationFailure_ChangesNothing() => AssertNameFailureAsync(
        (service, _, member, group) => service.As(Caller, member).LeaveAsync(group, null));

    [HumansFact]
    public Task Handover_NamePreparationFailure_ChangesNothing() => AssertNameFailureAsync(
        (service, coordinator, member, group) => service.As(Caller, coordinator).LeaveAsync(group, member));

    [HumansFact]
    public Task SetCoordinators_NamePreparationFailure_ChangesNothing() => AssertNameFailureAsync(
        (service, coordinator, member, group) => service.As(Caller, coordinator).SetCoordinatorsAsync(group, [member]));

    [HumansFact]
    public Task AppointCoordinators_NamePreparationFailure_ChangesNothing() => AssertNameFailureAsync(
        (service, coordinator, member, group) => service.As(Caller, coordinator).AppointCoordinatorsAsync(group, [member]));

    private async Task AssertNameFailureAsync(Func<WorkgroupService, Guid, Guid, Guid, Task> write)
    {
        var group = await SeedWorkgroupAsync();
        var coordinator = group.Members.Single().UserId;
        var member = SeedUser("Member");
        await AddMemberAsync(group.Id, member);
        var failure = new IOException("required name lookup failed");
        Users.GetUserInfoAsync(member, Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromException<UserInfo?>(failure));
        Users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromException<IReadOnlyDictionary<Guid, UserInfo>>(failure));
        await using var beforeContext = OpenContext();
        var before = await beforeContext.Members.Where(m => m.WorkgroupId == group.Id)
            .AsNoTracking().ToListAsync();
        var service = NewService();
        Func<Task> mutate = () => write(service, coordinator, member, group.Id);

        (await mutate.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(failure);

        await using var afterContext = OpenContext();
        var after = await afterContext.Members.Where(m => m.WorkgroupId == group.Id)
            .AsNoTracking().ToListAsync();
        after.Select(m => (m.Id, m.UserId, m.Role, m.LeftAt))
            .Should().BeEquivalentTo(before.Select(m => (m.Id, m.UserId, m.Role, m.LeftAt)));
        (await afterContext.LogEntries.AnyAsync(e => e.WorkgroupId == group.Id)).Should().BeFalse();
    }

    [HumansTheory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task SetCoordinators_OutsideOneOrTwo_ReturnsARefusal(int count)
    {
        var workgroup = await SeedWorkgroupAsync();
        var coordinator = workgroup.Members.Single().UserId;
        var others = Enumerable.Range(0, 3).Select(_ => SeedUser()).ToList();
        foreach (var id in others)
            await AddMemberAsync(workgroup.Id, id);

        IReadOnlyList<Guid> wanted = [.. new[] { coordinator }.Concat(others).Take(count)];

        var act = () => NewService().As(Caller, coordinator).SetCoordinatorsAsync(workgroup.Id, wanted);

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.CoordinatorCount);
    }

    [HumansFact]
    public async Task SetCoordinators_ANonMember_ReturnsARefusal()
    {
        var workgroup = await SeedWorkgroupAsync();
        var coordinator = workgroup.Members.Single().UserId;
        var stranger = SeedUser("Stranger");

        var act = () => NewService().As(Caller, coordinator).SetCoordinatorsAsync(
            workgroup.Id, [coordinator, stranger]);

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.CoordinatorsMustBeMembers);
    }

    [HumansTheory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task CoordinatorChanges_StateRules_ArePreserved(bool appointment, bool active)
    {
        var status = active ? WorkgroupStatus.Active : WorkgroupStatus.Dormant;
        var workgroup = await SeedWorkgroupAsync(status: status);
        var coordinator = workgroup.Members.Single().UserId;
        var second = SeedUser("Second");
        await AddMemberAsync(workgroup.Id, second);
        var actor = appointment ? SeedUser("Secretary") : coordinator;
        var service = NewService();

        var result = appointment
            ? await service.As(Caller, actor).AppointCoordinatorsAsync(workgroup.Id, [coordinator, second])
            : await service.As(Caller, actor).SetCoordinatorsAsync(workgroup.Id, [coordinator, second]);

        await using var ctx = OpenContext();
        var members = await ctx.Members.Where(m => m.WorkgroupId == workgroup.Id).ToListAsync();
        if (!appointment && status == WorkgroupStatus.Dormant)
        {
            result.Refusal!.Key.Should().Be(WorkgroupErrorKeys.Frozen);
            members.Single(m => m.UserId == second).Role.Should().Be(WorkgroupMemberRole.Member);
            (await ctx.LogEntries.AnyAsync()).Should().BeFalse();
            AuditLog.ReceivedCalls().Should().BeEmpty();
            return;
        }
        result.Refusal.Should().BeNull();
        members.Where(m => m.Role == WorkgroupMemberRole.Coordinator).Select(m => m.UserId)
            .Should().BeEquivalentTo([coordinator, second]);
        var log = await ctx.LogEntries.SingleAsync();
        log.Kind.Should().Be(WorkgroupLogKind.CoordinatorChanged);
        log.AuthorUserId.Should().Be(appointment ? null : actor);
        await AuditLog.Received(1).LogAsync(WorkgroupsAuditActions.WorkgroupCoordinatorsChanged,
            Arg.Any<string>(), workgroup.Id, Arg.Any<string>(), actor, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task Leave_LastCoordinatorNoReplacement_IsRefused()
    {
        var workgroup = await SeedWorkgroupAsync();
        var coordinator = workgroup.Members.Single().UserId;

        var act = () => NewService().As(Caller, coordinator).LeaveAsync(workgroup.Id, null);

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.LastCoordinatorNeedsReplacement);
    }

    [HumansFact]
    public async Task Leave_LastCoordinatorWithReplacement_PromotesThem()
    {
        var workgroup = await SeedWorkgroupAsync();
        var coordinator = workgroup.Members.Single().UserId;
        var replacement = SeedUser("Replacement");
        await AddMemberAsync(workgroup.Id, replacement);

        await NewService().As(Caller, coordinator).LeaveAsync(workgroup.Id, replacement);

        await using var ctx = OpenContext();
        var members = await ctx.Members.Where(m => m.WorkgroupId == workgroup.Id).ToListAsync();
        members.Single(m => m.UserId == coordinator).LeftAt.Should().NotBeNull();
        members.Single(m => m.UserId == replacement).Role.Should().Be(WorkgroupMemberRole.Coordinator);
    }

    [HumansFact]
    public async Task Leave_NotACoordinator_DoesNotRequireAReplacement()
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = SeedUser("Member");
        await AddMemberAsync(workgroup.Id, member);

        await NewService().As(Caller, member).LeaveAsync(workgroup.Id, null);

        await using var ctx = OpenContext();
        (await ctx.Members.SingleAsync(m => m.UserId == member)).LeftAt.Should().NotBeNull();
    }

    [HumansFact]
    public async Task Join_OnADormantGroup_ReturnsARefusal()
    {
        var workgroup = await SeedWorkgroupAsync(
            status: WorkgroupStatus.Dormant, dormantReason: WorkgroupDormantReason.Quiet);

        var act = () => NewService().As(Caller, SeedUser()).JoinAsync(workgroup.Id);

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.Frozen);
    }

    [HumansFact]
    public async Task Join_Twice_ReturnsARefusal()
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = SeedUser();
        await NewService().As(Caller, member).JoinAsync(workgroup.Id);

        var act = () => NewService().As(Caller, member).JoinAsync(workgroup.Id);

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.MembershipPending);
    }

    [HumansFact]
    public async Task Join_NewRequest_IsPendingNotMember()
    {
        var workgroup = await SeedWorkgroupAsync();
        var requester = SeedUser("Requester");

        await NewService().As(Caller, requester).JoinAsync(workgroup.Id);

        var info = (await NewService().GetByIdAsync(workgroup.Id))!;
        info.IsMember(requester).Should().BeFalse();
        info.IsPendingMember(requester).Should().BeTrue();
        info.CurrentMemberUserIds().Should().NotContain(requester);
        (await OpenContext().LogEntries.AnyAsync(e => e.WorkgroupId == workgroup.Id)).Should().BeFalse();
        NotificationCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApproveMember_CoordinatorOrAdmin_Admits(bool asAdmin)
    {
        var workgroup = await SeedWorkgroupAsync();
        var coordinator = workgroup.Members.Single().UserId;
        var requester = SeedUser("Requester");
        await AddMemberAsync(workgroup.Id, requester, isPending: true);
        var actor = asAdmin ? SeedUser("Secretary") : coordinator;

        var result = await NewService().As(Caller, actor).ApproveMemberAsync(workgroup.Id, requester);

        result.Refusal.Should().BeNull();
        var info = (await NewService().GetByIdAsync(workgroup.Id))!;
        info.IsMember(requester).Should().BeTrue();
        info.PendingMembers().Should().BeEmpty();
        (await OpenContext().LogEntries.SingleAsync(e => e.WorkgroupId == workgroup.Id)).Kind
            .Should().Be(WorkgroupLogKind.MemberJoined);
        await AuditLog.Received(1).LogAsync(WorkgroupsAuditActions.WorkgroupMembershipApproved, Arg.Any<string>(), workgroup.Id,
            Arg.Any<string>(), actor, requester, "User");
        await Notifications.Received(1).SendAsync(
            WorkgroupsNotificationSources.WorkgroupMembershipDecided,
            Arg.Any<Notifications.Contracts.NotificationClass>(),
            Arg.Any<Notifications.Contracts.NotificationPriority>(),
            Arg.Any<string>(), Arg.Is<IReadOnlyList<Guid>>(ids => ids.Single() == requester),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await GoogleSync.Received(1).RequestSyncAsync(workgroup.DriveFolderId!, CancellationToken.None);
    }

    [HumansFact]
    public async Task DeclineMember_Pending_ClosesRequest()
    {
        var workgroup = await SeedWorkgroupAsync();
        var coordinator = workgroup.Members.Single().UserId;
        var requester = SeedUser("Requester");
        await AddMemberAsync(workgroup.Id, requester, isPending: true);

        var result = await NewService().As(Caller, coordinator).DeclineMemberAsync(workgroup.Id, requester);

        result.Refusal.Should().BeNull();
        var row = await OpenContext().Members.SingleAsync(m => m.UserId == requester);
        row.LeftAt.Should().NotBeNull();
        (await NewService().GetByIdAsync(workgroup.Id))!.PendingMembers().Should().BeEmpty();
        (await OpenContext().LogEntries.AnyAsync(e => e.WorkgroupId == workgroup.Id)).Should().BeFalse();
        await AuditLog.Received(1).LogAsync(WorkgroupsAuditActions.WorkgroupMembershipDeclined, Arg.Any<string>(), workgroup.Id,
            Arg.Any<string>(), coordinator, requester, "User");
        await Notifications.Received(1).SendAsync(
            WorkgroupsNotificationSources.WorkgroupMembershipDecided,
            Arg.Any<Notifications.Contracts.NotificationClass>(),
            Arg.Any<Notifications.Contracts.NotificationPriority>(),
            Arg.Any<string>(), Arg.Is<IReadOnlyList<Guid>>(ids => ids.Single() == requester),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await GoogleSync.DidNotReceive().RequestSyncAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ApproveOrDecline_WithNoPendingRequest_ReturnsARefusal()
    {
        var workgroup = await SeedWorkgroupAsync();
        var coordinator = workgroup.Members.Single().UserId;
        var stranger = SeedUser("Stranger");

        (await NewService().As(Caller, coordinator).ApproveMemberAsync(workgroup.Id, stranger)).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.NoPendingRequest);
        (await NewService().As(Caller, coordinator).DeclineMemberAsync(workgroup.Id, stranger)).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.NoPendingRequest);
    }

    [HumansFact]
    public async Task AddMember_MergeAlias_ApprovesSurvivorPendingRequest()
    {
        var group = await SeedWorkgroupAsync();
        var coordinator = group.Members.Single().UserId;
        var survivor = SeedUser("Survivor");
        await AddMemberAsync(group.Id, survivor, isPending: true);
        var source = Guid.NewGuid();
        var survivorInfo = await Users.GetUserInfoAsync(survivor);
        Users.GetUserInfoAsync(source, Arg.Any<CancellationToken>()).Returns(new ValueTask<UserInfo?>(survivorInfo));

        (await NewService().As(Caller, coordinator).AddMemberAsync(group.Id, source)).Refusal.Should().BeNull();

        await using var ctx = OpenContext();
        var member = await ctx.Members.SingleAsync(m => m.UserId == survivor);
        member.IsPending.Should().NotBe(true);
        (await ctx.Members.CountAsync(m => m.UserId == source)).Should().Be(0);
        await AuditLog.Received(1).LogAsync(WorkgroupsAuditActions.WorkgroupMemberAdded, Arg.Any<string>(), group.Id,
            Arg.Any<string>(), coordinator, survivor, "User");
    }

    [HumansFact]
    public async Task AddMember_ByACoordinator_AdmitsDirectly()
    {
        var workgroup = await SeedWorkgroupAsync();
        var coordinator = workgroup.Members.Single().UserId;
        var newcomer = SeedUser("Newcomer");

        var result = await NewService().As(Caller, coordinator).AddMemberAsync(workgroup.Id, newcomer);

        result.Refusal.Should().BeNull();
        var info = (await NewService().GetByIdAsync(workgroup.Id))!;
        info.IsMember(newcomer).Should().BeTrue();
        (await OpenContext().LogEntries.SingleAsync(e => e.WorkgroupId == workgroup.Id)).Kind
            .Should().Be(WorkgroupLogKind.MemberJoined);
        await AuditLog.Received(1).LogAsync(WorkgroupsAuditActions.WorkgroupMemberAdded, Arg.Any<string>(), workgroup.Id,
            Arg.Any<string>(), coordinator, newcomer, "User");
        await GoogleSync.Received(1).RequestSyncAsync(workgroup.DriveFolderId!, CancellationToken.None);
    }

    [HumansFact]
    public async Task AddMember_WithAPendingRequest_ApprovesIt()
    {
        var workgroup = await SeedWorkgroupAsync();
        var coordinator = workgroup.Members.Single().UserId;
        var requester = SeedUser("Requester");
        await AddMemberAsync(workgroup.Id, requester, isPending: true);

        var result = await NewService().As(Caller, coordinator).AddMemberAsync(workgroup.Id, requester);

        result.Refusal.Should().BeNull();
        (await OpenContext().Members.Where(m => m.UserId == requester).ToListAsync())
            .Should().ContainSingle().Which.IsPending.Should().NotBe(true);
    }

    [HumansFact]
    public async Task AddMember_ExistingOrUnknownUser_IsRefused()
    {
        var workgroup = await SeedWorkgroupAsync();
        var coordinator = workgroup.Members.Single().UserId;

        (await NewService().As(Caller, coordinator).AddMemberAsync(workgroup.Id, coordinator)).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.AlreadyAMember);
        (await NewService().As(Caller, coordinator).AddMemberAsync(workgroup.Id, Guid.NewGuid())).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.NotFound);
    }

    [HumansFact]
    public async Task Leave_WhilePending_WithdrawsTheRequestWithoutALogEntry()
    {
        var workgroup = await SeedWorkgroupAsync();
        var requester = SeedUser("Requester");
        await AddMemberAsync(workgroup.Id, requester, isPending: true);

        var result = await NewService().As(Caller, requester).LeaveAsync(workgroup.Id, null);

        result.Refusal.Should().BeNull();
        (await OpenContext().Members.SingleAsync(m => m.UserId == requester)).LeftAt.Should().NotBeNull();
        (await OpenContext().LogEntries.AnyAsync(e => e.WorkgroupId == workgroup.Id)).Should().BeFalse();
        await GoogleSync.DidNotReceive().RequestSyncAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Leave_NamingAPendingRequesterAsReplacement_ReturnsARefusal()
    {
        var workgroup = await SeedWorkgroupAsync();
        var coordinator = workgroup.Members.Single().UserId;
        var requester = SeedUser("Requester");
        await AddMemberAsync(workgroup.Id, requester, isPending: true);

        var result = await NewService().As(Caller, coordinator).LeaveAsync(workgroup.Id, requester);

        result.Refusal!.Key.Should().Be(WorkgroupErrorKeys.CoordinatorsMustBeMembers);
        (await OpenContext().Members.SingleAsync(m => m.UserId == coordinator)).LeftAt.Should().BeNull();
    }

    [HumansFact]
    public Task Close_ClosesItsPendingRequests() => AssertPendingClosedAsync(
        (service, _, workgroup) => service.As(Caller, SeedUser("Secretary")).CloseAsync(workgroup, "Quiet"));

    [HumansFact]
    public Task Withdraw_ClosesItsPendingRequests() => AssertPendingClosedAsync(
        (service, _, workgroup) => service.As(Caller, SeedUser("Secretary")).WithdrawAsync(workgroup, "Withdrawn"));

    [HumansFact]
    public Task MarkDone_ClosesItsPendingRequests() => AssertPendingClosedAsync(
        (service, coordinator, workgroup) => service.As(Caller, coordinator).MarkDoneAsync(workgroup, WorkgroupDormantReason.Delivered));

    private async Task AssertPendingClosedAsync(
        Func<WorkgroupService, Guid, Guid, Task<WorkgroupMutationResult>> end)
    {
        var workgroup = await SeedWorkgroupAsync();
        var coordinator = workgroup.Members.Single().UserId;
        var requester = SeedUser("Requester");
        await AddMemberAsync(workgroup.Id, requester, isPending: true);
        var service = NewService();

        var result = await end(service, coordinator, workgroup.Id);

        result.Refusal.Should().BeNull();
        (await OpenContext().Members.SingleAsync(m => m.UserId == requester)).LeftAt.Should().NotBeNull();
        (await service.GetByIdAsync(workgroup.Id))!.PendingMembers().Should().BeEmpty();
    }

    [HumansFact]
    public async Task SetCoordinators_APendingMember_ReturnsARefusal()
    {
        var workgroup = await SeedWorkgroupAsync();
        var coordinator = workgroup.Members.Single().UserId;
        var requester = SeedUser("Requester");
        await AddMemberAsync(workgroup.Id, requester, isPending: true);

        var act = () => NewService().As(Caller, coordinator).SetCoordinatorsAsync(workgroup.Id, [requester]);

        (await act()).Refusal!.Key.Should().Be(WorkgroupErrorKeys.CoordinatorsMustBeMembers);
    }

    [HumansFact]
    public async Task RequestStatus_TwiceInARow_BothLand()
    {
        var workgroup = await SeedWorkgroupAsync();
        var requester = SeedUser("Curious");
        await NewService().As(Caller, requester).RequestStatusAsync(workgroup.Id, "How's it going?");

        await NewService().As(Caller, requester).RequestStatusAsync(workgroup.Id, "Again?");

        // Asking is not rate-limited: the section does not track who asked when.
        await using var ctx = OpenContext();
        (await ctx.LogEntries.CountAsync(
                e => e.WorkgroupId == workgroup.Id && e.Kind == WorkgroupLogKind.StatusRequested))
            .Should().Be(2);
    }

    [HumansFact]
    public async Task RequestStatus_TwoDifferentPeople_BothSucceed()
    {
        var workgroup = await SeedWorkgroupAsync();
        var first = SeedUser("First");
        var second = SeedUser("Second");
        await NewService().As(Caller, first).RequestStatusAsync(workgroup.Id, null);

        await NewService().As(Caller, second).RequestStatusAsync(workgroup.Id, null);

        await using var ctx = OpenContext();
        (await ctx.LogEntries.CountAsync(
                e => e.WorkgroupId == workgroup.Id && e.Kind == WorkgroupLogKind.StatusRequested))
            .Should().Be(2);
    }

    [HumansFact]
    public async Task EditingALogEntry_IsAudited()
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var today = Clock.GetCurrentInstant().InUtc().Date;
        var entryId = (await NewService().As(Caller, member).AddLogEntryAsync(
            workgroup.Id,
            new WorkgroupLogEntrySave(WorkgroupLogKind.Note, today, null, "First wording"))).Value;

        await NewService().As(Caller, member).UpdateLogEntryAsync(
            entryId,
            new WorkgroupLogEntrySave(WorkgroupLogKind.Note, today, null, "Second wording"));

        // The row is overwritten in place, so the audit entry is the only trace that the
        // members read something else before.
        await AuditLog.Received(1).LogAsync(
            WorkgroupsAuditActions.WorkgroupLogEntryUpdated, WorkgroupsAuditSubjectTypes.WorkgroupLogEntry, entryId,
            Arg.Any<string>(), member, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task EditingAMeeting_IsAudited()
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var now = Clock.GetCurrentInstant();
        var meetingId = (await NewService().As(Caller, member).CreateMeetingAsync(
            workgroup.Id,
            new WorkgroupMeetingSave("Sync", now, now.Plus(Duration.FromHours(1)), null, null, false))).Value;

        await NewService().As(Caller, member).UpdateMeetingAsync(
            meetingId,
            new WorkgroupMeetingSave("Sync, moved", now.Plus(Duration.FromDays(1)),
                now.Plus(Duration.FromDays(1)).Plus(Duration.FromHours(1)), null, null, false));

        await AuditLog.Received(1).LogAsync(
            WorkgroupsAuditActions.WorkgroupMeetingUpdated, WorkgroupsAuditSubjectTypes.WorkgroupMeeting, meetingId,
            Arg.Any<string>(), member, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task DeletingAMeeting_IsAudited()
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var now = Clock.GetCurrentInstant();
        var meetingId = (await NewService().As(Caller, member).CreateMeetingAsync(
            workgroup.Id,
            new WorkgroupMeetingSave("Sync", now, now.Plus(Duration.FromHours(1)), null, null, false))).Value;

        await NewService().As(Caller, member).DeleteMeetingAsync(meetingId);

        await AuditLog.Received(1).LogAsync(
            WorkgroupsAuditActions.WorkgroupMeetingDeleted, WorkgroupsAuditSubjectTypes.WorkgroupMeeting, meetingId,
            Arg.Any<string>(), member, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task Delete_Replayed_IsRefused()
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var now = Clock.GetCurrentInstant();
        var meetingId = (await NewService().As(Caller, member).CreateMeetingAsync(
            workgroup.Id,
            new WorkgroupMeetingSave("Sync", now, now.Plus(Duration.FromHours(1)), null, null, false))).Value;
        await NewService().As(Caller, member).DeleteMeetingAsync(meetingId);

        // The tombstoned row is still readable, so a replayed delete is refused rather than
        // re-stamped and audited a second time.
        var replay = async () => await NewService().As(Caller, member).DeleteMeetingAsync(meetingId);

        (await replay()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.NotFound);
        await AuditLog.Received(1).LogAsync(
            WorkgroupsAuditActions.WorkgroupMeetingDeleted, WorkgroupsAuditSubjectTypes.WorkgroupMeeting, meetingId,
            Arg.Any<string>(), member, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task EditingADeletedMeeting_IsRefused()
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var now = Clock.GetCurrentInstant();
        var meetingId = (await NewService().As(Caller, member).CreateMeetingAsync(
            workgroup.Id,
            new WorkgroupMeetingSave("Sync", now, now.Plus(Duration.FromHours(1)), null, null, false))).Value;
        await NewService().As(Caller, member).DeleteMeetingAsync(meetingId);

        // Same unfiltered read, same class of bug: a deleted meeting must not be editable either.
        var edit = async () => await NewService().As(Caller, member).UpdateMeetingAsync(
            meetingId,
            new WorkgroupMeetingSave("Back from the dead", now, now.Plus(Duration.FromHours(1)),
                null, null, false));

        (await edit()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.NotFound);
        await AuditLog.DidNotReceive().LogAsync(
            WorkgroupsAuditActions.WorkgroupMeetingUpdated, WorkgroupsAuditSubjectTypes.WorkgroupMeeting, meetingId,
            Arg.Any<string>(), member, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansTheory]
    [InlineData(nameof(WorkgroupLogKind.Registered))]
    [InlineData(nameof(WorkgroupLogKind.MemberJoined))]
    public async Task SystemLogEntries_CannotBeEditedOrDeleted(string kindName)
    {
        var kind = Enum.Parse<WorkgroupLogKind>(kindName);
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var entry = await AddLogEntryAsync(workgroup.Id, kind);

        var edit = await NewService().As(Caller, member).UpdateLogEntryAsync(
            entry.Id,
            new WorkgroupLogEntrySave(WorkgroupLogKind.Note, entry.OccurredOn, "Rewritten", "Rewritten body"));
        var delete = await NewService().As(Caller, member).DeleteLogEntryAsync(entry.Id);

        edit.Refusal!.Key.Should().Be(WorkgroupErrorKeys.SystemLogEntry);
        delete.Refusal!.Key.Should().Be(WorkgroupErrorKeys.SystemLogEntry);
        await using var ctx = OpenContext();
        var stored = await ctx.LogEntries.SingleAsync(e => e.Id == entry.Id);
        stored.Kind.Should().Be(kind);
        stored.Title.Should().BeNull();
        stored.Body.Should().BeNull();
    }

    [HumansFact]
    public async Task MeetingNotes_LinkOnlyToTheGroupsOwnMeeting()
    {
        var workgroup = await SeedWorkgroupAsync();
        var other = await SeedWorkgroupAsync(name: "Other group");
        var member = workgroup.Members.Single().UserId;
        var now = Clock.GetCurrentInstant();
        var own = await AddMeetingAsync(workgroup.Id, now);
        var foreign = await AddMeetingAsync(other.Id, now);
        WorkgroupLogEntrySave Notes(Guid meetingId) =>
            new(WorkgroupLogKind.MeetingNotes, now.InUtc().Date, "Sync", "Agreed the plan", meetingId);

        var linked = await NewService().As(Caller, member).AddLogEntryAsync(workgroup.Id, Notes(own.Id));
        var refused = await NewService().As(Caller, member).AddLogEntryAsync(workgroup.Id, Notes(foreign.Id));

        refused.Refusal!.Key.Should().Be(WorkgroupErrorKeys.NotFound);
        await using var ctx = OpenContext();
        (await ctx.LogEntries.SingleAsync(e => e.Id == linked.Value)).MeetingId.Should().Be(own.Id);
    }

    [HumansFact]
    public async Task MeetingNotes_StayEditableAfterTheirMeetingIsDeleted()
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var now = Clock.GetCurrentInstant();
        var meeting = await AddMeetingAsync(workgroup.Id, now);
        var save = new WorkgroupLogEntrySave(WorkgroupLogKind.MeetingNotes, now.InUtc().Date, "Sync", "Draft", meeting.Id);
        var entryId = (await NewService().As(Caller, member).AddLogEntryAsync(workgroup.Id, save)).Value;
        await NewService().As(Caller, member).DeleteMeetingAsync(meeting.Id);

        var edit = await NewService().As(Caller, member).UpdateLogEntryAsync(entryId, save with { Body = "Final" });

        edit.Refusal.Should().BeNull();
    }

    [HumansTheory]
    [InlineData("SECONDLY", false)]
    [InlineData("MINUTELY", false)]
    [InlineData("HOURLY", false)]
    [InlineData("SECONDLY", true)]
    [InlineData("MINUTELY", true)]
    [InlineData("HOURLY", true)]
    [InlineData("DAILY", false)]
    [InlineData("DAILY", true)]
    public async Task Meeting_RecurrenceFrequencyGuardHandlesValueWhitespace(string frequency, bool update)
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var now = Clock.GetCurrentInstant();
        var meeting = update ? await AddMeetingAsync(workgroup.Id, now) : null;
        var rule = $"FREQ= {frequency.ToLowerInvariant()} ;COUNT=2";
        var save = new WorkgroupMeetingSave("Changed", now, now.Plus(Duration.FromHours(1)),
            null, null, false, null, rule, "Europe/Madrid");
        AuditLog.ClearReceivedCalls();

        var result = update
            ? await NewService().As(Caller, member).UpdateMeetingAsync(meeting!.Id, save)
            : await NewService().As(Caller, member).CreateMeetingAsync(workgroup.Id, save);

        await using var ctx = OpenContext();
        var stored = await ctx.Meetings.ToListAsync();
        if (string.Equals(frequency, "DAILY", StringComparison.Ordinal))
        {
            result.Refusal.Should().BeNull();
            stored.Should().ContainSingle().Which.RecurrenceRule.Should().Be(rule);
            return;
        }
        result.Refusal.Should().NotBeNull();
        result.Refusal!.Key.Should().Be(WorkgroupErrorKeys.RecurrenceInvalid);
        if (update)
            stored.Should().ContainSingle().Which.RecurrenceRule.Should().Be(meeting!.RecurrenceRule);
        else
            stored.Should().BeEmpty();
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData("FREQ=WEEKLY", null)]
    [InlineData("FREQ=WEEKLY", "Mars/Olympus")]
    [InlineData("FREQ=FORTNIGHTLY", "Europe/Madrid")]
    [InlineData("FREQ=HOURLY", "Europe/Madrid")]
    public async Task RepeatingMeeting_InvalidRuleOrZone_IsRefused(string rule, string? zone)
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var now = Clock.GetCurrentInstant();

        var result = await NewService().As(Caller, member).CreateMeetingAsync(workgroup.Id,
            new WorkgroupMeetingSave("Sync", now, now.Plus(Duration.FromHours(1)), null, null, false, null, rule, zone));

        result.Refusal!.Key.Should().Be(WorkgroupErrorKeys.RecurrenceInvalid);
    }
}
