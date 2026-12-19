using Xunit;
using Humans.Notifications.Contracts;
using Humans.Users.Contracts;
using NSubstitute.ExceptionExtensions;
using NSubstitute;
using AwesomeAssertions;
using Humans.Workgroups.Domain;
using Humans.Workgroups.Services;
using Humans.Workgroups.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using NodaTime;
using Humans.Workgroups.Data;

namespace Humans.Workgroups.Tests.Services;

/// <summary>
/// The register's state machine (design §6 and §20): every allowed and disallowed
/// transition, the reasons requirement, and the Dormant freeze/unfreeze.
/// </summary>
public sealed class WorkgroupServiceLifecycleTests : WorkgroupsTestHarness
{
    public enum NoticeAudience { Coordinators, Board }

    [HumansTheory]
    [InlineData(NoticeAudience.Coordinators)]
    [InlineData(NoticeAudience.Board)]
    public async Task LifecycleEmails_MergedRecipients_AreDeduplicated(NoticeAudience audience)
    {
        var firstAlias = SeedUser("Archived first");
        var secondAlias = SeedUser("Archived second");
        var survivorId = SeedUser("Live recipient", language: "es");
        var otherId = SeedUser("Other recipient", language: "de");
        var survivor = (await Users.GetUserInfoAsync(survivorId))!;
        var other = (await Users.GetUserInfoAsync(otherId))!;
        var people = new Dictionary<Guid, UserInfo>
        {
            [firstAlias] = survivor,
            [secondAlias] = survivor,
            [survivorId] = survivor,
            [otherId] = other,
        };
        Users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(call => new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(
                call.Arg<IEnumerable<Guid>>().Where(people.ContainsKey).ToDictionary(id => id, id => people[id])));
        var group = await SeedWorkgroupAsync(
            status: audience == NoticeAudience.Coordinators ? WorkgroupStatus.Dormant : WorkgroupStatus.Applied,
            coordinatorUserId: firstAlias);
        if (audience == NoticeAudience.Coordinators)
            await AddMemberAsync(group.Id, secondAlias, WorkgroupMemberRole.Coordinator);
        else
            Roles.GetActiveUserIdsInRoleAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns([firstAlias, secondAlias, survivorId, otherId]);

        var service = NewService();
        var result = audience == NoticeAudience.Coordinators
            ? await service.As(Caller, survivorId).ReactivateAsync(group.Id)
            : await service.As(Caller, survivorId).ReferAsync(group.Id, "Review");

        result.Refusal.Should().BeNull();
        var messages = Email.ReceivedCalls().Select(call => call.GetArguments()[0])
            .Cast<Email.Contracts.EmailMessage>().ToList();
        messages.Select(message => message.UserId).Should().BeEquivalentTo(
            audience == NoticeAudience.Coordinators ? new Guid?[] { survivorId } : [survivorId, otherId]);
        var liveMessage = messages.Should().ContainSingle(message => message.UserId == survivorId).Subject;
        liveMessage.RecipientEmail.Should().Be(survivor.Email);
        liveMessage.RecipientName.Should().Be("Live recipient");
        liveMessage.Culture.Should().Be("es");
        liveMessage.Subject.Should().EndWith("#es");
    }

    [HumansTheory]
    [InlineData(NoticeAudience.Coordinators, UserState.Deleted)]
    [InlineData(NoticeAudience.Coordinators, UserState.Merged)]
    [InlineData(NoticeAudience.Board, UserState.Deleted)]
    [InlineData(NoticeAudience.Board, UserState.Merged)]
    public async Task LifecycleEmails_TombstoneRecipient_ContinuesLiveDelivery(NoticeAudience audience, UserState state)
    {
        var unavailable = SeedUser("Unavailable");
        var live = SeedUser("Live recipient");
        var snapshot = Assert.IsType<UserInfo>(await Users.GetUserInfoAsync(unavailable));
        var liveInfo = Assert.IsType<UserInfo>(await Users.GetUserInfoAsync(live));
        var people = new Dictionary<Guid, UserInfo> { [unavailable] = snapshot with { State = state }, [live] = liveInfo };
        Users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<IEnumerable<Guid>>().Where(people.ContainsKey).ToDictionary(id => id, id => people[id]));
        var group = await SeedWorkgroupAsync(
            status: audience == NoticeAudience.Coordinators ? WorkgroupStatus.Dormant : WorkgroupStatus.Applied,
            coordinatorUserId: live);
        if (audience == NoticeAudience.Coordinators)
            await AddMemberAsync(group.Id, unavailable, WorkgroupMemberRole.Coordinator);
        else
            Roles.GetActiveUserIdsInRoleAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([unavailable, live]);

        var result = audience == NoticeAudience.Coordinators
            ? await NewService().As(Caller, live).ReactivateAsync(group.Id)
            : await NewService().As(Caller, live).ReferAsync(group.Id, "Review");

        result.Refusal.Should().BeNull();
        await using var db = OpenContext();
        (await db.Workgroups.SingleAsync(w => w.Id == group.Id)).Status.Should().Be(
            audience == NoticeAudience.Coordinators ? WorkgroupStatus.Active : WorkgroupStatus.Referred);
        var messages = Email.ReceivedCalls().Select(call => call.GetArguments()[0]).Cast<Email.Contracts.EmailMessage>();
        messages.Should().ContainSingle().Which.UserId.Should().Be(live);
    }

    [HumansFact]
    public Task Register_LogSaveFailure_ChangesNothing() => AssertLogSaveFailureAsync(WorkgroupStatus.Applied,
        (service, actor, group) => service.As(Caller, actor).RegisterAsync(group.Id));

    [HumansFact]
    public Task Refer_LogSaveFailure_ChangesNothing() => AssertLogSaveFailureAsync(WorkgroupStatus.Applied,
        (service, actor, group) => service.As(Caller, actor).ReferAsync(group.Id, "Review"));

    [HumansFact]
    public Task Refuse_LogSaveFailure_ChangesNothing() => AssertLogSaveFailureAsync(WorkgroupStatus.Applied,
        (service, actor, group) => service.As(Caller, actor).RefuseAsync(group.Id, "Refused"));

    [HumansFact]
    public Task Withdraw_LogSaveFailure_ChangesNothing() => AssertLogSaveFailureAsync(WorkgroupStatus.Active,
        (service, actor, group) => service.As(Caller, actor).WithdrawAsync(group.Id, "Withdrawn"));

    [HumansFact]
    public Task Close_LogSaveFailure_ChangesNothing() => AssertLogSaveFailureAsync(WorkgroupStatus.Active,
        (service, actor, group) => service.As(Caller, actor).CloseAsync(group.Id, "Quiet"));

    [HumansFact]
    public Task MarkDone_LogSaveFailure_ChangesNothing() => AssertLogSaveFailureAsync(WorkgroupStatus.Active,
        (service, actor, group) => service.As(Caller, actor).MarkDoneAsync(group.Id, WorkgroupDormantReason.Delivered));

    [HumansFact]
    public Task Reactivate_LogSaveFailure_ChangesNothing() => AssertLogSaveFailureAsync(WorkgroupStatus.Dormant,
        (service, actor, group) => service.As(Caller, actor).ReactivateAsync(group.Id));

    [HumansFact]
    public Task EditRegister_LogSaveFailure_ChangesNothing() => AssertLogSaveFailureAsync(WorkgroupStatus.Active,
        (service, actor, group) => service.As(Caller, actor).EditRegisterAsync(group.Id,
            new WorkgroupRegisterEdit(group.Name, group.Purpose, "Changed deliverable",
                group.DeliverableKind, group.Audience, group.TargetDate, group.DiscordChannelUrl)));

    [HumansFact]
    public Task SetBudget_LogSaveFailure_ChangesNothing() => AssertLogSaveFailureAsync(WorkgroupStatus.Active,
        (service, actor, group) => service.As(Caller, actor).SetBudgetAsync(group.Id, new WorkgroupBudgetSave(200m, null)));

    private async Task AssertLogSaveFailureAsync(
        WorkgroupStatus status, Func<WorkgroupService, Guid, Workgroup, Task> write)
    {
        var group = await SeedWorkgroupAsync(status: status);
        group.DriveFolderId = "group-folder";
        group.HoldedAccountNumber = 62900160;
        group.HoldedAccountId = "account";
        group.BudgetAmount = 100m;
        await Db.SaveChangesAsync();
        await AddMemberAsync(group.Id, SeedUser("Pending"), isPending: true);
        var actor = group.Members.Single(m => m.IsPending != true).UserId;
        var options = new DbContextOptionsBuilder<WorkgroupsDbContext>(
                (DbContextOptions<WorkgroupsDbContext>)Db.GetService<IDbContextOptions>())
            .AddInterceptors(new FailWorkgroupLogSave()).Options;
        var service = NewService(new WorkgroupRepository(new TestDbContextFactory<WorkgroupsDbContext>(options)));
        Func<Task> mutate = () => write(service, actor, group);

        await mutate.Should().ThrowAsync<IOException>();

        await using var db = OpenContext();
        var saved = await db.Workgroups.AsNoTracking().Include(w => w.Members).SingleAsync();
        saved.Status.Should().Be(group.Status);
        saved.DormantReason.Should().Be(group.DormantReason);
        saved.Reasons.Should().Be(group.Reasons);
        saved.EndedAt.Should().Be(group.EndedAt);
        saved.RegisteredAt.Should().Be(group.RegisteredAt);
        saved.Deliverable.Should().Be(group.Deliverable);
        saved.BudgetAmount.Should().Be(group.BudgetAmount);
        saved.Members.Single(m => m.IsPending == true).LeftAt.Should().BeNull();
        (await db.LogEntries.CountAsync()).Should().Be(0);
        AuditLog.ReceivedCalls().Should().BeEmpty();
        NotificationCalls().Should().BeEmpty();
    }

    private sealed class FailWorkgroupLogSave : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<WorkgroupLogEntry>().Any(e => e.State == EntityState.Added))
                throw new IOException("Workgroup log persistence failed.");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reactivate_NotificationFault_StillRestoresRest(bool failRecipientLookup)
    {
        var group = await SeedWorkgroupAsync(status: WorkgroupStatus.Dormant);
        group.HoldedAccountNumber = 62900160;
        await Db.SaveChangesAsync();
        if (failRecipientLookup)
        {
            var lookups = 0;
            var coordinator = group.Members.Single().UserId;
            var person = await Users.GetUserInfoAsync(coordinator);
            Users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
                .Returns(_ => ++lookups == 1
                    ? throw new IOException("Recipient lookup failed")
                    : new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(
                        new Dictionary<Guid, UserInfo> { [coordinator] = person! }));
        }
        else
        {
            Notifications.SendAsync(Arg.Any<NotificationSourceDefinition>(), Arg.Any<NotificationClass>(),
                    Arg.Any<NotificationPriority>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<Guid>>(),
                    Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
                    Arg.Any<string?>(), Arg.Any<CancellationToken>())
                .ThrowsAsync(new IOException("Notification storage unavailable"));
        }

        var result = await NewService().As(Caller, group.Members.Single().UserId).ReactivateAsync(group.Id);

        result.Refusal.Should().BeNull();
        await using var db = OpenContext();
        (await db.Workgroups.SingleAsync(w => w.Id == group.Id)).Status.Should().Be(WorkgroupStatus.Active);
        (await db.LogEntries.CountAsync(e => e.WorkgroupId == group.Id)).Should().Be(1);
        AuditLog.ReceivedCalls().Should().ContainSingle();
        Email.ReceivedCalls().Should().ContainSingle();
        await GoogleSync.Received(1).RequestSyncAsync(group.DriveFolderId!, CancellationToken.None);
        await Finance.Received(1).SetExpenseAccountActiveAsync(62900160, true, CancellationToken.None);
        Logger.Entries.Should().Contain(e => e.Level == Microsoft.Extensions.Logging.LogLevel.Error);
    }

    [HumansFact]
    public async Task Refer_PendingApplication_EmailsBoard()
    {
        var group = await SeedWorkgroupAsync(status: WorkgroupStatus.Applied);
        var actor = group.Members.Single().UserId;
        Roles.GetActiveUserIdsInRoleAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([actor]);

        var result = await NewService().As(Caller, actor).ReferAsync(group.Id, "Review");

        result.Refusal.Should().BeNull();
        Email.ReceivedCalls().Should().ContainSingle();
        AuditLog.ReceivedCalls().Should().ContainSingle();
        await using var db = OpenContext();
        (await db.Workgroups.SingleAsync(w => w.Id == group.Id)).Status.Should().Be(WorkgroupStatus.Referred);
    }

    [HumansFact]
    public Task Refer_CommittedWriteFinishesAfterCancellation() => AssertCommittedWriteAsync(
        WorkgroupStatus.Applied, notifies: false, accountActive: null,
        (service, actor, group, _, ct) => service.As(Caller, actor).ReferAsync(group.Id, "Review", ct));

    [HumansFact]
    public Task Refuse_CommittedWriteFinishesAfterCancellation() => AssertCommittedWriteAsync(
        WorkgroupStatus.Applied, notifies: true, accountActive: null,
        (service, actor, group, _, ct) => service.As(Caller, actor).RefuseAsync(group.Id, "Refused", ct));

    [HumansFact]
    public Task Withdraw_CommittedWriteFinishesAfterCancellation() => AssertCommittedWriteAsync(
        WorkgroupStatus.Active, notifies: true, accountActive: false,
        (service, actor, group, _, ct) => service.As(Caller, actor).WithdrawAsync(group.Id, "Withdrawn", ct));

    [HumansFact]
    public Task Close_CommittedWriteFinishesAfterCancellation() => AssertCommittedWriteAsync(
        WorkgroupStatus.Active, notifies: true, accountActive: false,
        (service, actor, group, _, ct) => service.As(Caller, actor).CloseAsync(group.Id, "Quiet", ct));

    [HumansFact]
    public Task MarkDone_CommittedWriteFinishesAfterCancellation() => AssertCommittedWriteAsync(
        WorkgroupStatus.Active, notifies: true, accountActive: false,
        (service, actor, group, _, ct) => service.As(Caller, actor).MarkDoneAsync(group.Id, WorkgroupDormantReason.Delivered, ct));

    [HumansFact]
    public Task Reactivate_CommittedWriteFinishesAfterCancellation() => AssertCommittedWriteAsync(
        WorkgroupStatus.Dormant, notifies: true, accountActive: true,
        (service, actor, group, _, ct) => service.As(Caller, actor).ReactivateAsync(group.Id, ct));

    [HumansFact]
    public Task Disposition_CommittedWriteFinishesAfterCancellation() => AssertCommittedWriteAsync(
        WorkgroupStatus.Active, notifies: true, accountActive: null,
        (service, actor, _, document, ct) => service.As(Caller, actor)
            .RecordDispositionAsync(document.Id, WorkgroupDisposition.Accepted, "Accepted", ct));

    private async Task AssertCommittedWriteAsync(
        WorkgroupStatus status, bool notifies, bool? accountActive,
        Func<WorkgroupService, Guid, Workgroup, WorkgroupDocument, CancellationToken, Task> write)
    {
        var group = await SeedWorkgroupAsync(status: status);
        group.HoldedAccountNumber = 62900160;
        await Db.SaveChangesAsync();
        var actor = group.Members.Single().UserId;
        var document = await AddDocumentAsync(group.Id, WorkgroupDocumentStatus.Delivered);
        using var cancellation = new CancellationTokenSource();
        var real = new WorkgroupRepository(DbFactory);
        var repository = Substitute.For<IWorkgroupRepository>();
        repository.GetWorkgroupAsync(group.Id, Arg.Any<CancellationToken>())
            .Returns(c => real.GetWorkgroupAsync(group.Id, c.Arg<CancellationToken>()));
        repository.GetDocumentAsync(document.Id, Arg.Any<CancellationToken>())
            .Returns(c => real.GetDocumentAsync(document.Id, c.Arg<CancellationToken>()));
        repository.UpdateWorkgroupAsync(Arg.Any<Workgroup>(), Arg.Any<CancellationToken>(),
                Arg.Any<IReadOnlyList<WorkgroupLogEntry>?>(), Arg.Any<IReadOnlyList<WorkgroupMember>?>())
            .Returns(async c =>
            {
                c.Arg<CancellationToken>().Should().Be(cancellation.Token);
                await real.UpdateWorkgroupAsync(c.Arg<Workgroup>(), c.Arg<CancellationToken>(),
                    c.Arg<IReadOnlyList<WorkgroupLogEntry>?>(), c.Arg<IReadOnlyList<WorkgroupMember>?>());
                await cancellation.CancelAsync();
            });
        repository.UpdateDocumentAsync(Arg.Any<WorkgroupDocument>(), Arg.Any<CancellationToken>(),
                Arg.Any<IReadOnlyList<WorkgroupLogEntry>?>())
            .Returns(async c =>
            {
                c.Arg<CancellationToken>().Should().Be(cancellation.Token);
                await real.UpdateDocumentAsync(c.Arg<WorkgroupDocument>(), c.Arg<CancellationToken>(),
                    c.Arg<IReadOnlyList<WorkgroupLogEntry>?>());
                await cancellation.CancelAsync();
            });
        repository.AddLogEntryAsync(Arg.Any<WorkgroupLogEntry>(), Arg.Any<CancellationToken>())
            .Returns(c => real.AddLogEntryAsync(c.Arg<WorkgroupLogEntry>(), c.Arg<CancellationToken>()));
        Roles.GetActiveUserIdsInRoleAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([actor]);
        var service = NewService(repository);
        Func<Task> mutate = () => write(service, actor, group, document, cancellation.Token);

        await mutate.Should().NotThrowAsync();

        await using var db = OpenContext();
        (await db.LogEntries.CountAsync(e => e.WorkgroupId == group.Id)).Should().Be(1);
        await repository.DidNotReceive().AddLogEntryAsync(Arg.Any<WorkgroupLogEntry>(), cancellation.Token);
        AuditLog.ReceivedCalls().Should().ContainSingle();
        if (notifies)
            NotificationCalls().Should().ContainSingle().Which.GetArguments()
                .OfType<CancellationToken>().Should().ContainSingle().Which.Should().Be(CancellationToken.None);
        else
            NotificationCalls().Should().BeEmpty();
        Email.ReceivedCalls().Should().ContainSingle().Which.GetArguments()
            .OfType<CancellationToken>().Should().ContainSingle().Which.Should().Be(CancellationToken.None);
        if (accountActive is { } active)
            await Finance.Received(1).SetExpenseAccountActiveAsync(62900160, active, CancellationToken.None);
    }

    [HumansTheory]
    [InlineData("apply")]
    [InlineData("refer")]
    [InlineData("refuse")]
    public async Task Notices_LongNameWithDetail_KeepFullText(string action)
    {
        var name = new string('x', 200);
        var detail = string.Concat(Enumerable.Repeat("🚀", 1998)) + "tail";
        Guid id;
        string fullTitle;
        if (string.Equals(action, "apply", StringComparison.Ordinal))
        {
            id = (await NewService().As(Caller, SeedUser()).ApplyAsync(new WorkgroupApplication(
                name, "Purpose", "Report", WorkgroupDeliverableKind.Report,
                WorkgroupAudience.Board, null, null, null))).Value;
            fullTitle = $"Working group applied: {name}";
        }
        else
        {
            var group = await SeedWorkgroupAsync(status: WorkgroupStatus.Applied, name: name);
            group.Slug = "boundary-group";
            await Db.SaveChangesAsync();
            id = group.Id;
            if (string.Equals(action, "refer", StringComparison.Ordinal))
            {
                await NewService().As(Caller, SeedUser()).ReferAsync(id, detail);
                fullTitle = $"Referred to the Board: {name}";
            }
            else
            {
                await NewService().As(Caller, SeedUser()).RefuseAsync(id, detail);
                fullTitle = $"Refused: {name}";
            }
        }

        if (string.Equals(action, "refuse", StringComparison.Ordinal))
        {
            var args = NotificationCalls().Should().ContainSingle().Subject.GetArguments();
            args[3].Should().Be(fullTitle);
            args[5].Should().Be(detail);
        }
        else NotificationCalls().Should().BeEmpty();
        await using var ctx = OpenContext();
        var stored = await ctx.Workgroups.SingleAsync(w => w.Id == id);
        stored.Name.Should().Be(name);
        if (!string.Equals(action, "apply", StringComparison.Ordinal))
        {
            (await ctx.LogEntries.SingleAsync(e => e.WorkgroupId == id)).Body.Should().Be(detail);
        }
        if (string.Equals(action, "refuse", StringComparison.Ordinal))
            stored.Reasons.Should().Be(detail);
    }

    [HumansTheory]
    [InlineData(nameof(WorkgroupStatus.Applied))]
    [InlineData(nameof(WorkgroupStatus.Referred))]
    public async Task Register_FromAppliedOrReferred_Succeeds(string fromName)
    {
        var from = Enum.Parse<WorkgroupStatus>(fromName);

        var workgroup = await SeedWorkgroupAsync(status: from, driveFolderId: null);

        await NewService().As(Caller, SeedUser("Secretary")).RegisterAsync(workgroup.Id);

        await using var ctx = OpenContext();
        var reloaded = await ctx.Workgroups.SingleAsync(w => w.Id == workgroup.Id);
        reloaded.Status.Should().Be(WorkgroupStatus.Active);
        reloaded.DriveFolderId.Should().NotBeNullOrEmpty();
        reloaded.RegisteredAt.Should().NotBeNull();
    }

    [HumansTheory]
    [InlineData(nameof(WorkgroupStatus.Active))]
    [InlineData(nameof(WorkgroupStatus.Refused))]
    [InlineData(nameof(WorkgroupStatus.Withdrawn))]
    [InlineData(nameof(WorkgroupStatus.Dormant))]
    public async Task Register_FromAnyOtherStatus_ReturnsARefusal(string fromName)
    {
        var from = Enum.Parse<WorkgroupStatus>(fromName);

        var workgroup = await SeedWorkgroupAsync(status: from);

        var act = () => NewService().As(Caller, SeedUser()).RegisterAsync(workgroup.Id);

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.WrongStatus);
    }

    [HumansFact]
    public async Task Refer_FromApplied_Succeeds()
    {
        var workgroup = await SeedWorkgroupAsync(status: WorkgroupStatus.Applied);

        await NewService().As(Caller, SeedUser()).ReferAsync(workgroup.Id, "Maybe a conflict");

        await using var ctx = OpenContext();
        (await ctx.Workgroups.SingleAsync(w => w.Id == workgroup.Id)).Status
            .Should().Be(WorkgroupStatus.Referred);
    }

    [HumansTheory]
    [InlineData(nameof(WorkgroupStatus.Referred))]
    [InlineData(nameof(WorkgroupStatus.Active))]
    [InlineData(nameof(WorkgroupStatus.Dormant))]
    public async Task Refer_FromAnyOtherStatus_ReturnsARefusal(string fromName)
    {
        var from = Enum.Parse<WorkgroupStatus>(fromName);

        var workgroup = await SeedWorkgroupAsync(status: from);

        var act = () => NewService().As(Caller, SeedUser()).ReferAsync(workgroup.Id, null);

        (await act()).Refusal.Should().NotBeNull();
    }

    [HumansTheory]
    [InlineData(nameof(WorkgroupStatus.Applied), "en", "en")]
    [InlineData(nameof(WorkgroupStatus.Referred), "en", "en")]
    [InlineData(nameof(WorkgroupStatus.Applied), "es", "es")]
    [InlineData(nameof(WorkgroupStatus.Applied), null, "en")]
    [InlineData(nameof(WorkgroupStatus.Applied), "", "en")]
    [InlineData(nameof(WorkgroupStatus.Applied), "pt", "en")]
    [InlineData(nameof(WorkgroupStatus.Applied), "fr-FR", "en")]
    [InlineData(nameof(WorkgroupStatus.Applied), "not a culture!", "en")]
    public async Task Refuse_AppliedOrReferredWithReasons_Succeeds(
        string fromName, string? language, string expectedLanguage)
    {
        using var culture = new Base.Extensions.CultureScope("fr");
        var from = Enum.Parse<WorkgroupStatus>(fromName);
        var coordinator = SeedUser("Coordinator", language: language!);
        var workgroup = await SeedWorkgroupAsync(status: from, coordinatorUserId: coordinator);

        await NewService().As(Caller, SeedUser()).RefuseAsync(workgroup.Id, "Duplicates an existing group");

        await using var ctx = OpenContext();
        var reloaded = await ctx.Workgroups.SingleAsync(w => w.Id == workgroup.Id);
        reloaded.Status.Should().Be(WorkgroupStatus.Refused);
        reloaded.Reasons.Should().Be("Duplicates an existing group");
        var message = Email.ReceivedCalls().Should().ContainSingle().Which.GetArguments()[0]
            .Should().BeOfType<Email.Contracts.EmailMessage>().Subject;
        message.Subject.Should().EndWith($"#{expectedLanguage}");
        message.RecipientName.Should().Be("Coordinator");
        System.Globalization.CultureInfo.CurrentUICulture.Name.Should().Be("fr");
    }

    [HumansTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Refuse_WithoutReasons_ReturnsARefusal(string? reasons)
    {
        var workgroup = await SeedWorkgroupAsync(status: WorkgroupStatus.Applied);

        var act = () => NewService().As(Caller, SeedUser()).RefuseAsync(workgroup.Id, reasons!);

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.ReasonsRequired);
    }

    [HumansFact]
    public async Task Refuse_FromActive_ReturnsARefusal()
    {
        var workgroup = await SeedWorkgroupAsync(status: WorkgroupStatus.Active);

        var act = () => NewService().As(Caller, SeedUser()).RefuseAsync(workgroup.Id, "reasons");

        (await act()).Refusal.Should().NotBeNull();
    }

    [HumansTheory]
    [InlineData(nameof(WorkgroupStatus.Active))]
    [InlineData(nameof(WorkgroupStatus.Dormant))]
    public async Task Withdraw_ActiveOrDormantWithReasons_Succeeds(string fromName)
    {
        var from = Enum.Parse<WorkgroupStatus>(fromName);

        var workgroup = await SeedWorkgroupAsync(status: from);

        await NewService().As(Caller, SeedUser()).WithdrawAsync(workgroup.Id, "No longer needed");

        await using var ctx = OpenContext();
        var reloaded = await ctx.Workgroups.SingleAsync(w => w.Id == workgroup.Id);
        reloaded.Status.Should().Be(WorkgroupStatus.Withdrawn);
        reloaded.Reasons.Should().Be("No longer needed");
        reloaded.DormantReason.Should().BeNull();
    }

    [HumansFact]
    public async Task Withdraw_WithoutReasons_ReturnsARefusal()
    {
        var workgroup = await SeedWorkgroupAsync(status: WorkgroupStatus.Active);

        var act = () => NewService().As(Caller, SeedUser()).WithdrawAsync(workgroup.Id, " ");

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.ReasonsRequired);
    }

    [HumansTheory]
    [InlineData(nameof(WorkgroupStatus.Applied))]
    [InlineData(nameof(WorkgroupStatus.Referred))]
    [InlineData(nameof(WorkgroupStatus.Refused))]
    public async Task Withdraw_FromAnyOtherStatus_ReturnsARefusal(string fromName)
    {
        var from = Enum.Parse<WorkgroupStatus>(fromName);

        var workgroup = await SeedWorkgroupAsync(status: from);

        var act = () => NewService().As(Caller, SeedUser()).WithdrawAsync(workgroup.Id, "reasons");

        (await act()).Refusal.Should().NotBeNull();
    }

    [HumansFact]
    public async Task Close_ActiveWithReasons_EndsDormantQuiet()
    {
        var workgroup = await SeedWorkgroupAsync(status: WorkgroupStatus.Active);

        await NewService().As(Caller, SeedUser()).CloseAsync(workgroup.Id, "Two months of silence");

        await using var ctx = OpenContext();
        var reloaded = await ctx.Workgroups.SingleAsync(w => w.Id == workgroup.Id);
        reloaded.Status.Should().Be(WorkgroupStatus.Dormant);
        reloaded.DormantReason.Should().Be(WorkgroupDormantReason.Quiet);
    }

    [HumansFact]
    public async Task Close_WithoutReasons_ReturnsARefusal()
    {
        var workgroup = await SeedWorkgroupAsync(status: WorkgroupStatus.Active);

        var act = () => NewService().As(Caller, SeedUser()).CloseAsync(workgroup.Id, "");

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.ReasonsRequired);
    }

    [HumansTheory]
    [InlineData(nameof(WorkgroupStatus.Applied))]
    [InlineData(nameof(WorkgroupStatus.Dormant))]
    [InlineData(nameof(WorkgroupStatus.Withdrawn))]
    public async Task Close_FromAnyOtherStatus_ReturnsARefusal(string fromName)
    {
        var from = Enum.Parse<WorkgroupStatus>(fromName);

        var workgroup = await SeedWorkgroupAsync(status: from);

        var act = () => NewService().As(Caller, SeedUser()).CloseAsync(workgroup.Id, "reasons");

        (await act()).Refusal.Should().NotBeNull();
    }

    [HumansFact]
    public async Task Reactivate_FromDormant_RestoresActive()
    {
        var workgroup = await SeedWorkgroupAsync(
            status: WorkgroupStatus.Dormant, dormantReason: WorkgroupDormantReason.Quiet);

        await NewService().As(Caller, SeedUser()).ReactivateAsync(workgroup.Id);

        await using var ctx = OpenContext();
        var reloaded = await ctx.Workgroups.SingleAsync(w => w.Id == workgroup.Id);
        reloaded.Status.Should().Be(WorkgroupStatus.Active);
        reloaded.DormantReason.Should().BeNull();
        reloaded.EndedAt.Should().BeNull();
    }

    [HumansTheory]
    [InlineData(nameof(WorkgroupStatus.Active))]
    [InlineData(nameof(WorkgroupStatus.Applied))]
    [InlineData(nameof(WorkgroupStatus.Withdrawn))]
    public async Task Reactivate_FromAnyOtherStatus_ReturnsARefusal(string fromName)
    {
        var from = Enum.Parse<WorkgroupStatus>(fromName);

        var workgroup = await SeedWorkgroupAsync(status: from);

        var act = () => NewService().As(Caller, SeedUser()).ReactivateAsync(workgroup.Id);

        (await act()).Refusal.Should().NotBeNull();
    }

    [HumansTheory]
    [InlineData(nameof(WorkgroupDormantReason.Delivered))]
    [InlineData(nameof(WorkgroupDormantReason.Abandoned))]
    public async Task MarkDone_WithAllowedReason_EndsTheGroup(string reasonName)
    {
        var reason = Enum.Parse<WorkgroupDormantReason>(reasonName);

        var workgroup = await SeedWorkgroupAsync(status: WorkgroupStatus.Active);
        var member = workgroup.Members.Single().UserId;

        await NewService().As(Caller, member).MarkDoneAsync(workgroup.Id, reason);

        await using var ctx = OpenContext();
        var reloaded = await ctx.Workgroups.SingleAsync(w => w.Id == workgroup.Id);
        reloaded.Status.Should().Be(WorkgroupStatus.Dormant);
        reloaded.DormantReason.Should().Be(reason);
    }

    [HumansFact]
    public async Task MarkDone_WithQuietReason_ReturnsARefusal()
    {
        var workgroup = await SeedWorkgroupAsync(status: WorkgroupStatus.Active);
        var member = workgroup.Members.Single().UserId;

        var act = () => NewService().As(Caller, member).MarkDoneAsync(workgroup.Id, WorkgroupDormantReason.Quiet);

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.DoneReasonInvalid);
    }

    [HumansFact]
    public async Task MarkDone_CommentWindowOpen_IsRefused()
    {
        var workgroup = await SeedWorkgroupAsync(status: WorkgroupStatus.Active);
        var member = workgroup.Members.Single().UserId;
        var now = Clock.GetCurrentInstant();
        await AddDocumentAsync(
            workgroup.Id,
            status: WorkgroupDocumentStatus.Published,
            categories: ["Scope"],
            opensAt: now - Duration.FromHours(1),
            closesAt: now + Duration.FromHours(1));

        var act = () => NewService().As(Caller, member).MarkDoneAsync(workgroup.Id, WorkgroupDormantReason.Delivered);

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.CommentsStillOpen);
    }

    [HumansFact]
    public async Task DormantGroup_RejectsAddingALogEntry()
    {
        var workgroup = await SeedWorkgroupAsync(
            status: WorkgroupStatus.Dormant, dormantReason: WorkgroupDormantReason.Quiet);
        var member = workgroup.Members.Single().UserId;

        var act = () => NewService().As(Caller, member).AddLogEntryAsync(
            workgroup.Id,
            new WorkgroupLogEntrySave(WorkgroupLogKind.Update, Clock.GetCurrentInstant().InUtc().Date, null, "Body"));

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.Frozen);
    }

    [HumansFact]
    public async Task DormantGroup_RejectsCreatingAMeeting()
    {
        var workgroup = await SeedWorkgroupAsync(
            status: WorkgroupStatus.Dormant, dormantReason: WorkgroupDormantReason.Quiet);
        var member = workgroup.Members.Single().UserId;
        var now = Clock.GetCurrentInstant();

        var act = () => NewService().As(Caller, member).CreateMeetingAsync(
            workgroup.Id,
            new WorkgroupMeetingSave("Meeting", now, now.Plus(Duration.FromHours(1)), null, null, false));

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.Frozen);
    }

    [HumansFact]
    public async Task DormantGroup_RejectsCreatingADocument()
    {
        var workgroup = await SeedWorkgroupAsync(
            status: WorkgroupStatus.Dormant, dormantReason: WorkgroupDormantReason.Quiet);
        var member = workgroup.Members.Single().UserId;

        var act = () => NewService().As(Caller, member).CreateDocumentAsync(
            workgroup.Id, new WorkgroupDocumentSave("Title", WorkgroupDocumentKind.Deliverable, "Body"));

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.Frozen);
    }

    [HumansFact]
    public async Task DormantGroup_RejectsEditingTheRegister()
    {
        var workgroup = await SeedWorkgroupAsync(
            status: WorkgroupStatus.Dormant, dormantReason: WorkgroupDormantReason.Quiet);
        var member = workgroup.Members.Single().UserId;

        var act = () => NewService().As(Caller, member).EditRegisterAsync(
            workgroup.Id,
            new WorkgroupRegisterEdit("New name", "Purpose", "Deliverable",
                WorkgroupDeliverableKind.Report, WorkgroupAudience.Board, null, null));

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.Frozen);
    }

    [HumansFact]
    public async Task DormantGroup_RejectsRespondingToAComment()
    {
        var workgroup = await SeedWorkgroupAsync(
            status: WorkgroupStatus.Dormant, dormantReason: WorkgroupDormantReason.Quiet);
        var member = workgroup.Members.Single().UserId;
        var document = await AddDocumentAsync(workgroup.Id, WorkgroupDocumentStatus.Delivered, deliveredAt: Clock.GetCurrentInstant());
        var comment = await AddCommentAsync(document.Id);

        var act = () => NewService().As(Caller, member).RespondToCommentAsync(
            comment.Id, WorkgroupCommentDisposition.Accepted, "Thanks");

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.Frozen);
    }

    [HumansFact]
    public async Task Reactivate_UnfreezesMemberWork()
    {
        var workgroup = await SeedWorkgroupAsync(
            status: WorkgroupStatus.Dormant, dormantReason: WorkgroupDormantReason.Quiet);
        var member = workgroup.Members.Single().UserId;
        var service = NewService();
        await service.As(Caller, SeedUser()).ReactivateAsync(workgroup.Id);

        await service.As(Caller, member).AddLogEntryAsync(
            workgroup.Id,
            new WorkgroupLogEntrySave(WorkgroupLogKind.Note, Clock.GetCurrentInstant().InUtc().Date, null, "Back at it"));

        await using var ctx = OpenContext();
        (await ctx.LogEntries.CountAsync(e => e.WorkgroupId == workgroup.Id && e.Kind == WorkgroupLogKind.Note))
            .Should().Be(1);
    }

    /// <summary>
    /// Design §5 lists comments among the member mutations a Dormant group rejects. Close and
    /// Withdraw leave an already-open comment window alone, so without the status check in
    /// <c>AddCommentAsync</c> anyone could keep commenting on a closed group's document.
    /// </summary>
    [HumansFact]
    public async Task AddComment_DormantGroupOpenWindow_IsFrozen()
    {
        var workgroup = await SeedWorkgroupAsync(status: WorkgroupStatus.Active);
        var now = Clock.GetCurrentInstant();
        var document = await AddDocumentAsync(
            workgroup.Id, WorkgroupDocumentStatus.Published, categories: ["Scope"],
            opensAt: now.Minus(Duration.FromDays(1)), closesAt: now.Plus(Duration.FromDays(1)));

        // The Secretary closes the group for silence while the comment window is still open.
        await NewService().As(Caller, SeedUser()).CloseAsync(workgroup.Id, "Quiet for two months");

        var commenter = SeedUser("A member of the public");
        var act = () => NewService().As(Caller, commenter).AddCommentAsync(document.Id, "Scope", "Still allowed?");

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.Frozen);
    }

    [HumansFact]
    public async Task Reactivate_ClearsTheReasonsOfTheClose()
    {
        var workgroup = await SeedWorkgroupAsync();
        var secretary = SeedUser();
        await NewService().As(Caller, secretary).CloseAsync(workgroup.Id, "Quiet for two months");

        await NewService().As(Caller, secretary).ReactivateAsync(workgroup.Id);

        await using var ctx = OpenContext();
        (await ctx.Workgroups.SingleAsync(w => w.Id == workgroup.Id)).Reasons.Should().BeNull();
    }
}
