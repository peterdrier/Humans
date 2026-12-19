using Humans.Base.Authorization;
using System.Net;
using AwesomeAssertions.Execution;
using Humans.Base.Extensions;
using Humans.Email.Contracts;
using Humans.Users.Contracts;
using AwesomeAssertions;
using Xunit;
using Humans.Audit.Contracts;
using Humans.Notifications.Contracts;
using Humans.Preapprovals.Contracts;
using Humans.Preapprovals.Domain;
using Humans.Preapprovals.Data;
using Humans.Preapprovals.Services;
using Humans.Preapprovals.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using NodaTime;

namespace Humans.Preapprovals.Tests.Services;

/// <summary>Issue, issue-many, apply, approve, decline, revoke, change amount: the rules and their audit.</summary>
public sealed class GrantTests : PreapprovalsTestHarness
{
    [HumansFact]
    public async Task GetMeters_ClaimDeadline_UsesLocalDay()
    {
        var person = SeedUser();
        var program = await SeedProgramAsync(claimBy: Today);
        var grant = await SeedGrantAsync(program, person);
        var service = NewService();
        var meter = (await service.GetMetersAsync(person)).Should().ContainSingle().Subject;
        meter.PromptKeys.Should().ContainSingle().Which.Should().Be(
            (PreapprovalsNotificationSources.PreapprovalFileBy.Name, PreapprovalNotices.FileBySourceKey(grant.Id)));
        SetToday(Today.PlusDays(1));
        (await service.GetMetersAsync(person)).Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetMeters_ManagerReplacement_InheritsWorkWithoutAlerts()
    {
        var manager = SeedUser();
        var replacement = SeedUser();
        var program = await SeedProgramAsync(managers: manager);
        var application = await SeedGrantAsync(program, status: GrantStatus.Applied);
        var service = NewService();
        (await service.GetMetersAsync(manager)).Should().ContainSingle();
        (await service.GetMetersAsync(replacement)).Should().BeEmpty();
        await using (var db = OpenContext())
        {
            var membership = await db.Managers.SingleAsync(m => m.ProgramId == program.Id);
            db.Managers.Remove(membership);
            db.Managers.Add(new ProgramManager
            {
                ProgramId = program.Id,
                UserId = replacement,
                AddedByUserId = replacement,
                AddedAt = Clock.GetCurrentInstant(),
            });
            await db.SaveChangesAsync();
        }
        (await service.GetMetersAsync(manager)).Should().BeEmpty();
        var meter = (await service.GetMetersAsync(replacement)).Should().ContainSingle().Subject;
        meter.PromptKeys.Should().Contain((PreapprovalsNotificationSources.PreapprovalApplicationReceived.Name,
            PreapprovalNotices.RequestSourceKey(application.Id)));
        Notifications.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetMeters_UnrelatedAdministrator_GetsNoManagerWork()
    {
        var program = await SeedProgramAsync(managers: SeedUser());
        await SeedGrantAsync(program, status: GrantStatus.Applied);
        var admin = SeedUser();
        GrantRoles(admin, "Admin");
        (await NewService().GetMetersAsync(admin)).Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData("issue")]
    [InlineData("batch")]
    [InlineData("apply")]
    [InlineData("edit")]
    public async Task GrantWrites_RefuseUnavailablePeopleWithoutSavingOrDispatching(string operation)
    {
        var actor = SeedUser();
        var valid = SeedUser();
        var unavailable = SeedUser();
        Users.GetUserInfoAsync(unavailable, Arg.Any<CancellationToken>())
            .Returns((UserInfo?)null);
        var program = await SeedProgramAsync();
        var pending = string.Equals(operation, "edit", StringComparison.Ordinal)
            ? await SeedGrantAsync(program, beneficiary: unavailable, status: GrantStatus.Applied)
            : null;
        var service = NewService();

        var refusal = operation switch
        {
            "issue" => (await service.As(Caller, actor).IssueAsync(program.Id, unavailable, null, null)).Refusal,
            "batch" => (await service.As(Caller, actor).IssueManyAsync(program.Id, [valid, unavailable])).Refusal,
            _ => (await service.ApplyAsync(program.Id, unavailable, "Changed note", null)).Refusal,
        };

        refusal!.Key.Should().Be(PreapprovalErrorKeys.PersonUnavailable);
        await using var db = OpenContext();
        var grants = await db.Grants.ToListAsync();
        if (pending is not null)
        {
            var unchanged = grants.Should().ContainSingle().Which;
            unchanged.Id.Should().Be(pending.Id);
            unchanged.ApplicationNote.Should().Be(pending.ApplicationNote);
            unchanged.MaxAmount.Should().Be(pending.MaxAmount);
            unchanged.UpdatedAt.Should().Be(pending.UpdatedAt);
        }
        else
            grants.Should().BeEmpty();
        AuditLog.ReceivedCalls().Should().BeEmpty();
        Notifications.ReceivedCalls().Should().BeEmpty();
        NotificationResolve.ReceivedCalls().Should().BeEmpty();
        Email.ReceivedCalls().Should().BeEmpty();
    }

    public static TheoryData<string, GrantStatus?, Func<GrantTests, Guid, Guid, Guid, Guid, CancellationToken, Task>, int, int, int> CancelledMutations => new()
    {
        { "issue", null, (t, actor, program, person, _, ct) => t.NewService().As(t.Caller, actor).IssueAsync(program, person, null, null, ct), 1, 1, 1 },
        { "issue-many", null, (t, actor, program, person, _, ct) => t.NewService().As(t.Caller, actor).IssueManyAsync(program, [person, t.SeedUser()], ct), 2, 2, 2 },
        { "apply", null, (t, _, program, person, _, ct) => t.NewService().ApplyAsync(program, person, "Saved note", null, ct), 1, 1, 1 },
        { "edit-application", GrantStatus.Applied, (t, _, program, person, _, ct) => t.NewService().ApplyAsync(program, person, "Saved note", null, ct), 0, 1, 1 },
        { "approve", GrantStatus.Applied, (t, actor, program, _, grant, ct) => t.NewService().As(t.Caller, actor).ApproveAsync(program, grant, null, ct), 1, 1, 1 },
        { "decline", GrantStatus.Applied, (t, actor, program, _, grant, ct) => t.NewService().As(t.Caller, actor).DeclineAsync(program, grant, "Declined", ct), 1, 1, 1 },
        { "revoke", GrantStatus.Open, (t, actor, program, _, grant, ct) => t.NewService().As(t.Caller, actor).RevokeAsync(program, grant, "Revoked", ct), 1, 1, 1 },
        { "change-amount", GrantStatus.Open, (t, actor, program, _, grant, ct) => t.NewService().As(t.Caller, actor).ChangeAmountAsync(program, grant, 400m, ct), 1, 1, 1 },
    };

    [HumansTheory]
    [MemberData(nameof(CancelledMutations))]
    public async Task GrantMutation_CompletesNoticesAfterRequestCancellationFollowingSave(
        string operation, GrantStatus? seeded,
        Func<GrantTests, Guid, Guid, Guid, Guid, CancellationToken, Task> mutate,
        int notices, int emails, int grants)
    {
        var actor = SeedUser("Manager");
        var beneficiary = SeedUser("Beneficiary");
        var program = await SeedProgramAsync(managers: actor);
        var grant = seeded is { } status ? await SeedGrantAsync(program, beneficiary, status: status) : null;
        using var request = new CancellationTokenSource();
        AuditLog.LogAsync(Arg.Any<AuditActionDefinition>(), Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(),
                Arg.Any<Guid>(), Arg.Any<Guid?>(), Arg.Any<string?>())
            .Returns(async _ => await request.CancelAsync());
        Notifications.SendAsync(Arg.Any<NotificationSourceDefinition>(), Arg.Any<NotificationClass>(),
                Arg.Any<NotificationPriority>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<Guid>>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => { call.Arg<CancellationToken>().ThrowIfCancellationRequested(); return Task.CompletedTask; });
        Email.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>())
            .Returns(call => { call.Arg<CancellationToken>().ThrowIfCancellationRequested(); return Task.CompletedTask; });
        await mutate(this, actor, program.Id, beneficiary, grant?.Id ?? Guid.Empty, request.Token);

        request.IsCancellationRequested.Should().BeTrue();
        Notifications.ReceivedCalls().Should().HaveCount(notices, operation);
        Email.ReceivedCalls().Should().HaveCount(emails, operation);
        foreach (var call in Notifications.ReceivedCalls().Concat(Email.ReceivedCalls()).Concat(NotificationResolve.ReceivedCalls()))
            ((CancellationToken)call.GetArguments()[^1]!).CanBeCanceled.Should().BeFalse();
        await using var stored = OpenContext();
        (await stored.Grants.CountAsync()).Should().Be(grants, operation);
    }

    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Apply_ManagerDeliveryFails_ContinuesOthers(bool notificationFails)
    {
        var managers = new[]
        {
            SeedUser("English manager"),
            SeedUser("Spanish manager", language: "es"),
            SeedUser("Second Spanish manager", language: "es"),
        };
        var program = await SeedProgramAsync(managers: managers);
        var applicant = SeedUser("Applicant");
        var failure = new IOException("First manager delivery failed");
        var notificationAttempts = 0;
        var emailAttempts = 0;
        Notifications.SendAsync(Arg.Any<NotificationSourceDefinition>(), Arg.Any<NotificationClass>(),
                Arg.Any<NotificationPriority>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<Guid>>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ => notificationFails && ++notificationAttempts == 1
                ? Task.FromException(failure) : Task.CompletedTask);
        Email.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>())
            .Returns(_ => !notificationFails && ++emailAttempts == 1
                ? Task.FromException(failure) : Task.CompletedTask);

        var result = await NewService().ApplyAsync(program.Id, applicant, "Saved note", null);

        result.Refusal.Should().BeNull();
        await using var stored = OpenContext();
        var grant = (await stored.Grants.ToListAsync()).Should().ContainSingle().Subject;
        grant.Id.Should().Be(result.Value);
        grant.Status.Should().Be(GrantStatus.Applied);
        grant.ApplicationNote.Should().Be("Saved note");
        var notices = Notifications.ReceivedCalls().Select(call => call.GetArguments()).ToList();
        notices.Should().HaveCount(2);
        notices.SelectMany(args => (IReadOnlyList<Guid>)args[4]!).Should().BeEquivalentTo(managers);
        foreach (var notice in notices)
        {
            notice[0].Should().Be(PreapprovalsNotificationSources.PreapprovalApplicationReceived);
            notice[9].Should().Be(PreapprovalNotices.RequestSourceKey(grant.Id));
        }
        var emails = Email.ReceivedCalls().Select(call => (EmailMessage)call.GetArguments()[0]!).ToList();
        emails.Should().HaveCount(3);
        emails.Select(message => message.UserId).Should().BeEquivalentTo(managers.Select(id => (Guid?)id));
        Logger.Entries.Should().ContainSingle(entry => ReferenceEquals(entry.Exception, failure));
        await AuditLog.Received(1).LogAsync(PreapprovalsAuditActions.PreapprovalGrantApplied, PreapprovalsAuditSubjectTypes.Grant,
            grant.Id, Arg.Any<string>(), applicant, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Notices_UseCanonicalEmailRecipient_OncePerMergedPerson(bool managerNotice)
    {
        var archived = Guid.NewGuid();
        var survivor = SeedUser("Ana", language: "ca", mergedIds: [archived]);
        var person = (await Users.GetUserInfoAsync(survivor))!;
        Users.GetUserInfoAsync(archived, Arg.Any<CancellationToken>()).Returns(person);
        Users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(call => new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(
                call.Arg<IEnumerable<Guid>>().Distinct()
                    .Where(id => id == archived || id == survivor).ToDictionary(id => id, _ => person)));
        var program = await SeedProgramAsync(managers: managerNotice ? [archived, survivor] : []);
        var service = NewService();

        if (managerNotice)
            (await service.ApplyAsync(program.Id, SeedUser("Applicant"), null, null)).Refusal.Should().BeNull();
        else
            (await service.As(Caller, SeedUser("Actor")).IssueAsync(program.Id, archived, null, null)).Refusal.Should().BeNull();

        var messages = Email.ReceivedCalls().Select(call => (EmailMessage)call.GetArguments()[0]!).ToList();
        var message = messages.Should().ContainSingle().Subject;
        message.UserId.Should().Be(survivor);
        message.RecipientEmail.Should().Be(person.Email);
        message.RecipientName.Should().Be("Ana");
        message.Culture.Should().Be("ca");
    }

    [HumansFact]
    public async Task Issue_ManagerOfOtherProgram_IsDenied()
    {
        CallerIsAdmin = false;
        var manager = SeedUser("Manager");
        await SeedProgramAsync(name: "A", managers: manager);
        var other = await SeedProgramAsync(name: "B");

        var act = () => NewService().As(Caller, manager).IssueAsync(other.Id, SeedUser("Person"), null, null);

        await act.Should().ThrowAsync<AccessDeniedException>();
        await using var db = OpenContext();
        (await db.Grants.AnyAsync()).Should().BeFalse();
    }

    [HumansFact]
    public async Task Issue_FixedProgram_CopiesPerPersonAmount()
    {
        var program = await SeedProgramAsync(perPerson: 300m);
        var person = SeedUser("Person", language: "de");
        var actor = SeedUser("Manager");

        var result = await NewService().As(Caller, actor).IssueAsync(program.Id, person, null, "Fire Lotus");

        result.Refusal.Should().BeNull();
        var grant = await ReadGrantAsync(result.Value);
        grant.MaxAmount.Should().Be(300m);
        grant.Status.Should().Be(GrantStatus.Open);
        grant.DecidedByUserId.Should().Be(actor);
        grant.DecidedAt.Should().Be(Clock.GetCurrentInstant());
        grant.Label.Should().Be("Fire Lotus");
        await AuditLog.Received(1).LogAsync(PreapprovalsAuditActions.PreapprovalGrantIssued, PreapprovalsAuditSubjectTypes.Grant, grant.Id, Arg.Any<string>(), actor, program.Id, PreapprovalsAuditSubjectTypes.Program);
        await Notifications.Received(1).SendAsync(PreapprovalsNotificationSources.PreapprovalFileBy, NotificationClass.Actionable, NotificationPriority.Normal,
            Arg.Any<string>(), Arg.Is<IReadOnlyList<Guid>>(r => r.Single() == person), Arg.Any<string?>(), $"/Preapprovals/{program.Id}",
            Arg.Any<string?>(), Arg.Any<string?>(), PreapprovalNotices.FileBySourceKey(grant.Id), Arg.Any<CancellationToken>());
        await Email.Received(1).SendAsync(Arg.Is<EmailMessage>(m => m.TemplateName == "preapproval_issued" && m.Culture == "de"), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Issue_Fixed_RefusesAnAmount()
    {
        var program = await SeedProgramAsync();
        var result = await NewService().As(Caller, SeedUser()).IssueAsync(program.Id, SeedUser(), 250m, null);
        result.Refusal!.Key.Should().Be(PreapprovalErrorKeys.AmountNotAllowed);
    }

    [HumansTheory]
    [InlineData(null, PreapprovalErrorKeys.AmountRequired)]
    [InlineData(0, PreapprovalErrorKeys.AmountPositive)]
    [InlineData(-1, PreapprovalErrorKeys.AmountPositive)]
    public async Task Issue_PerGrant_RequiresPositiveAmount(int? amount, string key)
    {
        var program = await SeedProgramAsync(kind: ProgramKind.PerGrantAmount, perPerson: null);
        var result = await NewService().As(Caller, SeedUser()).IssueAsync(program.Id, SeedUser(), amount, null);
        result.Refusal!.Key.Should().Be(key);
    }

    [HumansFact]
    public async Task Issue_CeilingExceeded_IsRefused()
    {
        var program = await SeedProgramAsync(kind: ProgramKind.PerGrantAmount, perPerson: null, ceiling: 1000m);
        await SeedGrantAsync(program, amount: 600m);
        await SeedGrantAsync(program, amount: 900m, status: GrantStatus.Revoked);

        var result = await NewService().As(Caller, SeedUser()).IssueAsync(program.Id, SeedUser(), 500m, null);

        result.Refusal!.Key.Should().Be(PreapprovalErrorKeys.CeilingExceeded);
        result.Refusal.Args[0].Should().Be("400.00 €");
    }

    [HumansFact]
    public async Task Issue_ClosedOrPastDeadline_Refused()
    {
        var closed = await SeedProgramAsync(status: ProgramStatus.Closed);
        var past = await SeedProgramAsync(claimBy: Today.PlusDays(-1));
        var service = NewService();
        (await service.As(Caller, SeedUser()).IssueAsync(closed.Id, SeedUser(), null, null)).Refusal!.Key.Should().Be(PreapprovalErrorKeys.ProgramClosed);
        (await service.As(Caller, SeedUser()).IssueAsync(past.Id, SeedUser(), null, null)).Refusal!.Key.Should().Be(PreapprovalErrorKeys.DeadlinePassed);
    }

    [HumansFact]
    public async Task IssueMany_AllOrNothing_AgainstCeiling()
    {
        var program = await SeedProgramAsync(perPerson: 300m, ceiling: 1000m);
        var people = new[] { SeedUser("A"), SeedUser("B"), SeedUser("C"), SeedUser("D") };

        var result = await NewService().As(Caller, SeedUser()).IssueManyAsync(program.Id, people);

        result.Refusal!.Key.Should().Be(PreapprovalErrorKeys.CeilingExceeded);
        (await OpenContext().Grants.CountAsync()).Should().Be(0);
    }

    private async Task<(Guid Archived, Guid Survivor, Guid ProgramId, Guid Actor)> ArrangeMergedBeneficiaryAsync()
    {
        var archived = Guid.NewGuid();
        var survivor = SeedUser("Survivor", mergedIds: [archived]);
        var snapshot = await Users.GetUserInfoAsync(survivor);
        Users.GetUserInfoAsync(archived, Arg.Any<CancellationToken>()).Returns(new ValueTask<UserInfo?>(snapshot));
        var program = await SeedProgramAsync(perPerson: 300m, ceiling: 300m);
        return (archived, survivor, program.Id, SeedUser("Actor"));
    }

    private async Task AssertSingleGrantForAsync(Guid survivor)
    {
        await using var db = OpenContext();
        var grant = (await db.Grants.ToListAsync()).Should().ContainSingle().Subject;
        grant.BeneficiaryUserId.Should().Be(survivor);
        grant.MaxAmount.Should().Be(300m);
    }

    [HumansFact]
    public async Task Issue_MergedBeneficiary_ResolvesToSurvivor()
    {
        var (archived, survivor, program, actor) = await ArrangeMergedBeneficiaryAsync();

        (await NewService().As(Caller, actor).IssueAsync(program, archived, null, null)).Refusal.Should().BeNull();

        await AssertSingleGrantForAsync(survivor);
    }

    [HumansFact]
    public async Task IssueMany_MergedBeneficiary_ResolvesToSurvivor()
    {
        var (archived, survivor, program, actor) = await ArrangeMergedBeneficiaryAsync();

        var result = await NewService().As(Caller, actor).IssueManyAsync(program, [archived, survivor, archived]);

        result.Refusal.Should().BeNull();
        result.Value.Should().ContainSingle();
        await AssertSingleGrantForAsync(survivor);
    }

    [HumansFact]
    public async Task Apply_MergedBeneficiary_ResolvesToSurvivor()
    {
        var (archived, survivor, program, _) = await ArrangeMergedBeneficiaryAsync();

        (await NewService().ApplyAsync(program, archived, null, null)).Refusal.Should().BeNull();

        await AssertSingleGrantForAsync(survivor);
    }

    [HumansFact]
    public async Task IssueMany_IssuesOnePerDistinctPerson_PerGrantRefused()
    {
        var program = await SeedProgramAsync(perPerson: 300m, ceiling: 1000m);
        var a = SeedUser("A"); var b = SeedUser("B");
        var service = NewService();
        var actor = SeedUser("Manager");

        var result = await service.As(Caller, actor).IssueManyAsync(program.Id, [a, b, a]);

        result.Refusal.Should().BeNull();
        result.Value!.Count.Should().Be(2);
        foreach (var id in result.Value)
        {
            var grant = await ReadGrantAsync(id);
            grant.DecidedByUserId.Should().Be(actor);
            grant.DecidedAt.Should().Be(Clock.GetCurrentInstant());
        }
        (await OpenContext().Grants.ToListAsync()).Should().OnlyContain(g => g.MaxAmount == 300m && g.Status == GrantStatus.Open);

        var perGrant = await SeedProgramAsync(kind: ProgramKind.PerGrantAmount, perPerson: null);
        (await service.As(Caller, SeedUser()).IssueManyAsync(perGrant.Id, [a])).Refusal!.Key.Should().Be(PreapprovalErrorKeys.IssueManyFixedOnly);
        (await service.As(Caller, SeedUser()).IssueManyAsync(program.Id, [])).Refusal!.Key.Should().Be(PreapprovalErrorKeys.NoBeneficiaries);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Apply_OverlappingScopedRequests_EditOnePendingApplication(bool throughMergedAlias)
    {
        var program = await SeedProgramAsync(kind: ProgramKind.PerGrantAmount, perPerson: null);
        var archived = Guid.NewGuid();
        var applicant = SeedUser("Applicant", mergedIds: throughMergedAlias ? [archived] : []);
        var person = await Users.GetUserInfoAsync(applicant);
        Users.GetUserInfoAsync(archived, Arg.Any<CancellationToken>()).Returns(person);
        var actual = new PreapprovalRepository(DbFactory);
        var repository = Substitute.For<IPreapprovalRepository>();
        repository.GetProgramAsync(program.Id, Arg.Any<CancellationToken>())
            .Returns(call => actual.GetProgramAsync(program.Id, call.Arg<CancellationToken>()));
        repository.UpdateGrantAsync(Arg.Any<PreapprovalGrant>(), Arg.Any<CancellationToken>())
            .Returns(call => actual.UpdateGrantAsync(call.Arg<PreapprovalGrant>(), call.Arg<CancellationToken>()));
        var saving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inserts = 0;
        repository.AddGrantsAsync(Arg.Any<IReadOnlyList<PreapprovalGrant>>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                if (Interlocked.Increment(ref inserts) == 1)
                {
                    saving.SetResult();
                    await release.Task.WaitAsync(TestContext.Current.CancellationToken);
                }
                await actual.AddGrantsAsync(call.Arg<IReadOnlyList<PreapprovalGrant>>(), call.Arg<CancellationToken>());
            });
        PreapprovalService ScopedService() => new(FixedOrgTimeZone.Madrid, repository, Users, Finance, NewNotices(), NewCaller(), AuditLog, Clock, Logger);
        var first = ScopedService().ApplyAsync(program.Id, applicant, "First note", 400m);
        await saving.Task.WaitAsync(TestContext.Current.CancellationToken);
        var next = ScopedService().ApplyAsync(program.Id, throughMergedAlias ? archived : applicant, "Latest note", 450m);
        release.SetResult();

        var results = await Task.WhenAll(first, next).WaitAsync(TestContext.Current.CancellationToken);

        results.Should().OnlyContain(result => result.Refusal == null);
        results[1].Value.Should().Be(results[0].Value);
        await using var db = OpenContext();
        var row = (await db.Grants.ToListAsync()).Should().ContainSingle().Subject;
        row.BeneficiaryUserId.Should().Be(applicant);
        row.Status.Should().Be(GrantStatus.Applied);
        row.ApplicationNote.Should().Be("Latest note");
        row.MaxAmount.Should().Be(450m);
        row.RequestedAmount.Should().Be(450m);
    }

    [HumansFact]
    public async Task Apply_SecondSubmit_EditsRow()
    {
        var manager = SeedUser("Manager");
        var program = await SeedProgramAsync(kind: ProgramKind.PerGrantAmount, perPerson: null, managers: manager);
        var applicant = SeedUser("Applicant");
        var service = NewService();

        var first = await service.ApplyAsync(program.Id, applicant, "Flame effects", 400m);
        var second = await service.ApplyAsync(program.Id, applicant, "Bigger flame effects", 450m);

        first.Refusal.Should().BeNull();
        second.Value.Should().Be(first.Value);
        var grants = await OpenContext().Grants.ToListAsync();
        var grant = grants.Should().ContainSingle().Subject;
        grant.Status.Should().Be(GrantStatus.Applied);
        grant.RequestedAmount.Should().Be(450m);
        grant.MaxAmount.Should().Be(450m);
        grant.ApplicationNote.Should().Be("Bigger flame effects");
        await Notifications.Received(1).SendAsync(PreapprovalsNotificationSources.PreapprovalApplicationReceived, NotificationClass.Actionable, NotificationPriority.Normal,
            Arg.Any<string>(), Arg.Is<IReadOnlyList<Guid>>(r => r.Single() == manager), Arg.Is<string?>(b => b!.Contains("Applicant")),
            $"/Preapprovals/Admin/{program.Id}", Arg.Any<string?>(), Arg.Any<string?>(), PreapprovalNotices.RequestSourceKey(grant.Id), Arg.Any<CancellationToken>());
        await NotificationResolve.DidNotReceive().ResolveBySourceKeyAsync(PreapprovalsNotificationSources.PreapprovalApplicationReceived, PreapprovalNotices.RequestSourceKey(grant.Id), applicant, CancellationToken.None);
        await AuditLog.Received(2).LogAsync(PreapprovalsAuditActions.PreapprovalGrantApplied, PreapprovalsAuditSubjectTypes.Grant, grant.Id, Arg.Any<string>(), applicant, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Apply_NameLookupFails_StillSaves(
        bool isUpdate, bool failEmailLookup)
    {
        var manager = SeedUser("Manager");
        var applicant = SeedUser("Applicant");
        var program = await SeedProgramAsync(managers: manager);
        var service = NewService();
        Guid? originalId = null;
        if (isUpdate)
            originalId = (await service.ApplyAsync(program.Id, applicant, "Original note", null)).Value;
        var person = await Users.GetUserInfoAsync(applicant);
        Notifications.ClearReceivedCalls();
        Email.ClearReceivedCalls();
        AuditLog.ClearReceivedCalls();
        var lookups = 0;
        Users.GetUserInfoAsync(applicant, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            // Membership lookup succeeds; one later, post-save channel fails during enrichment.
            if (++lookups == (failEmailLookup && !isUpdate ? 3 : 2))
                throw new IOException("Applicant name lookup failed");
            return new ValueTask<UserInfo?>(person);
        });

        var result = await service.ApplyAsync(program.Id, applicant, "Saved note", null);

        result.Refusal.Should().BeNull();
        var grant = (await OpenContext().Grants.ToListAsync()).Should().ContainSingle().Subject;
        grant.Id.Should().Be(result.Value);
        if (isUpdate) grant.Id.Should().Be(originalId!.Value);
        grant.ApplicationNote.Should().Be("Saved note");
        grant.Status.Should().Be(GrantStatus.Applied);
        Notifications.ReceivedCalls().Should().HaveCount(!isUpdate && failEmailLookup ? 1 : 0);
        Email.ReceivedCalls().Should().HaveCount(!isUpdate && !failEmailLookup ? 1 : 0);
        await AuditLog.Received(1).LogAsync(PreapprovalsAuditActions.PreapprovalGrantApplied, PreapprovalsAuditSubjectTypes.Grant,
            grant.Id, Arg.Any<string>(), applicant, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task Apply_UnderMergedId_EditsThePendingRow()
    {
        var program = await SeedProgramAsync();
        var oldId = Guid.NewGuid();
        var applicant = SeedUser("Applicant", mergedIds: [oldId]);
        await SeedGrantAsync(program, beneficiary: oldId, status: GrantStatus.Applied);

        await NewService().ApplyAsync(program.Id, applicant, "again", null);

        (await OpenContext().Grants.CountAsync()).Should().Be(1);
    }

    [HumansFact]
    public async Task Apply_FixedProgram_IgnoresRequestedAmount()
    {
        var fixedProgram = await SeedProgramAsync(perPerson: 300m);
        var perGrant = await SeedProgramAsync(kind: ProgramKind.PerGrantAmount, perPerson: null);
        var service = NewService();

        var result = await service.ApplyAsync(fixedProgram.Id, SeedUser(), null, 999m);
        (await ReadGrantAsync(result.Value)).Should().Match<PreapprovalGrant>(g => g.MaxAmount == 300m && g.RequestedAmount == null);
        (await service.ApplyAsync(perGrant.Id, SeedUser(), null, null)).Refusal!.Key.Should().Be(PreapprovalErrorKeys.AmountRequired);
        (await service.ApplyAsync(perGrant.Id, SeedUser(), null, 0m)).Refusal!.Key.Should().Be(PreapprovalErrorKeys.AmountPositive);
    }

    [HumansFact]
    public async Task Apply_ClosedNotAcceptingOrPastDeadline_Refused()
    {
        var closed = await SeedProgramAsync(status: ProgramStatus.Closed);
        var notAccepting = await SeedProgramAsync(acceptsApplications: false);
        var past = await SeedProgramAsync(claimBy: Today.PlusDays(-1));
        var service = NewService();
        (await service.ApplyAsync(closed.Id, SeedUser(), null, null)).Refusal!.Key.Should().Be(PreapprovalErrorKeys.ProgramClosed);
        (await service.ApplyAsync(notAccepting.Id, SeedUser(), null, null)).Refusal!.Key.Should().Be(PreapprovalErrorKeys.NotAcceptingApplications);
        (await service.ApplyAsync(past.Id, SeedUser(), null, null)).Refusal!.Key.Should().Be(PreapprovalErrorKeys.DeadlinePassed);
        (await OpenContext().Grants.CountAsync()).Should().Be(0);
    }

    public static TheoryData<string, GrantStatus, Func<GrantTests, Guid, Guid, Guid, Task<string?>>, bool> ForeignGrantMutations
    {
        get
        {
            (string Name, GrantStatus Seeded, Func<GrantTests, Guid, Guid, Guid, Task<string?>> Call)[] mutations =
            [
                ("approve", GrantStatus.Applied, async (t, actor, program, grant) => (await t.NewService().As(t.Caller, actor).ApproveAsync(program, grant, null)).Refusal?.Key),
                ("decline", GrantStatus.Applied, async (t, actor, program, grant) => (await t.NewService().As(t.Caller, actor).DeclineAsync(program, grant, "Declined")).Refusal?.Key),
                ("revoke", GrantStatus.Claimed, async (t, actor, program, grant) => (await t.NewService().As(t.Caller, actor).RevokeAsync(program, grant, "Revoked")).Refusal?.Key),
                ("amount", GrantStatus.Claimed, async (t, actor, program, grant) => (await t.NewService().As(t.Caller, actor).ChangeAmountAsync(program, grant, 400m)).Refusal?.Key),
            ];
            var rows = new TheoryData<string, GrantStatus, Func<GrantTests, Guid, Guid, Guid, Task<string?>>, bool>();
            foreach (var (name, seeded, call) in mutations)
                foreach (var missingGrant in new[] { false, true })
                    rows.Add(name, seeded, call, missingGrant);
            return rows;
        }
    }

    [HumansTheory]
    [MemberData(nameof(ForeignGrantMutations))]
    public async Task GrantMutation_RefusesMissingOrForeignGrant_WithoutChangingCommitments(
        string operation, GrantStatus seeded, Func<GrantTests, Guid, Guid, Guid, Task<string?>> mutate, bool missingGrant)
    {
        var actor = SeedUser("Manager");
        var routed = await SeedProgramAsync(name: "A", managers: actor);
        var other = await SeedProgramAsync(name: "B");
        var grant = await SeedGrantAsync(other, amount: 300m, status: seeded, expenseReportId: Guid.NewGuid());
        var targetId = missingGrant ? Guid.NewGuid() : grant.Id;
        Clock.Advance(Duration.FromDays(2));

        var refusalKey = await mutate(this, actor, routed.Id, targetId);

        refusalKey.Should().Be(PreapprovalErrorKeys.NotFound, operation);
        (await ReadGrantAsync(grant.Id)).Should().BeEquivalentTo(grant, options => options.Excluding(g => g.Program));
        AuditLog.ReceivedCalls().Should().BeEmpty();
        Notifications.ReceivedCalls().Should().BeEmpty();
        NotificationResolve.ReceivedCalls().Should().BeEmpty();
        Email.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task Approve_PerGrant_LowersToAmount()
    {
        var program = await SeedProgramAsync(kind: ProgramKind.PerGrantAmount, perPerson: null, ceiling: 1000m);
        await SeedGrantAsync(program, amount: 700m);
        var person = SeedUser("Person");
        var application = await SeedGrantAsync(program, beneficiary: person, amount: 500m, status: GrantStatus.Applied, requestedAmount: 500m);
        var actor = SeedUser("Manager");
        var service = NewService();

        (await service.As(Caller, actor).ApproveAsync(program.Id, application.Id, null)).Refusal!.Key.Should().Be(PreapprovalErrorKeys.CeilingExceeded);
        var result = await service.As(Caller, actor).ApproveAsync(program.Id, application.Id, 300m);

        result.Refusal.Should().BeNull();
        var grant = await ReadGrantAsync(application.Id);
        grant.Status.Should().Be(GrantStatus.Open);
        grant.MaxAmount.Should().Be(300m);
        grant.RequestedAmount.Should().Be(500m);
        grant.DecidedByUserId.Should().Be(actor);
        await NotificationResolve.Received(1).ResolveBySourceKeyAsync(PreapprovalsNotificationSources.PreapprovalApplicationReceived, PreapprovalNotices.RequestSourceKey(grant.Id), actor, CancellationToken.None);
        await Notifications.Received(1).SendAsync(PreapprovalsNotificationSources.PreapprovalFileBy, NotificationClass.Actionable, NotificationPriority.Normal,
            Arg.Any<string>(), Arg.Is<IReadOnlyList<Guid>>(r => r.Single() == person), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<string?>(), Arg.Any<string?>(), PreapprovalNotices.FileBySourceKey(grant.Id), Arg.Any<CancellationToken>());
        await AuditLog.Received(1).LogAsync(PreapprovalsAuditActions.PreapprovalGrantApproved, PreapprovalsAuditSubjectTypes.Grant, grant.Id, Arg.Is<string>(s => s.Contains("requested 500.00 €")), actor, program.Id, PreapprovalsAuditSubjectTypes.Program);
    }

    [HumansFact]
    public async Task Approve_FixedProgram_UsesPerPersonAmount()
    {
        var program = await SeedProgramAsync(perPerson: 300m);
        var application = await SeedGrantAsync(program, amount: 300m, status: GrantStatus.Applied);
        var service = NewService();

        (await service.As(Caller, SeedUser()).ApproveAsync(program.Id, application.Id, 200m)).Refusal!.Key.Should().Be(PreapprovalErrorKeys.AmountNotAllowed);
        (await service.As(Caller, SeedUser()).ApproveAsync(program.Id, application.Id, null)).Refusal.Should().BeNull();
        (await ReadGrantAsync(application.Id)).MaxAmount.Should().Be(300m);
    }

    [HumansFact]
    public async Task Approve_NotAppliedOrClosed_IsRefused()
    {
        var program = await SeedProgramAsync();
        var open = await SeedGrantAsync(program);
        var closed = await SeedProgramAsync(status: ProgramStatus.Closed);
        var application = await SeedGrantAsync(closed, status: GrantStatus.Applied);
        var service = NewService();
        (await service.As(Caller, SeedUser()).ApproveAsync(program.Id, open.Id, null)).Refusal!.Key.Should().Be(PreapprovalErrorKeys.WrongStatus);
        (await service.As(Caller, SeedUser()).ApproveAsync(closed.Id, application.Id, null)).Refusal!.Key.Should().Be(PreapprovalErrorKeys.ProgramClosed);
    }

    [HumansFact]
    public async Task Decline_NotApplied_IsRefused()
    {
        var program = await SeedProgramAsync();
        var open = await SeedGrantAsync(program);
        (await NewService().As(Caller, SeedUser()).DeclineAsync(program.Id, open.Id, null)).Refusal!.Key.Should().Be(PreapprovalErrorKeys.WrongStatus);
        (await ReadGrantAsync(open.Id)).Status.Should().Be(GrantStatus.Open);
    }

    [HumansFact]
    public async Task Decline_Applied_NotifiesWithNote()
    {
        var program = await SeedProgramAsync();
        var person = SeedUser("Person");
        var application = await SeedGrantAsync(program, beneficiary: person, status: GrantStatus.Applied);
        var actor = SeedUser("Manager");

        var result = await NewService().As(Caller, actor).DeclineAsync(program.Id, application.Id, "Not this year");

        result.Refusal.Should().BeNull();
        var grant = await ReadGrantAsync(application.Id);
        grant.Status.Should().Be(GrantStatus.Declined);
        grant.DecidedByUserId.Should().Be(actor);
        await NotificationResolve.Received(1).ResolveBySourceKeyAsync(PreapprovalsNotificationSources.PreapprovalApplicationReceived, PreapprovalNotices.RequestSourceKey(grant.Id), actor, CancellationToken.None);
        await Notifications.Received(1).SendAsync(PreapprovalsNotificationSources.PreapprovalGrantDecided, NotificationClass.Informational, NotificationPriority.Normal,
            Arg.Any<string>(), Arg.Is<IReadOnlyList<Guid>>(r => r.Single() == person), Arg.Is<string?>(b => b!.Contains("Not this year")),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), null, Arg.Any<CancellationToken>());
        await Email.Received(1).SendAsync(Arg.Is<EmailMessage>(m => m.TemplateName == "preapproval_declined"), Arg.Any<CancellationToken>());
        await AuditLog.Received(1).LogAsync(PreapprovalsAuditActions.PreapprovalGrantDeclined, PreapprovalsAuditSubjectTypes.Grant, grant.Id, Arg.Is<string>(s => s.Contains("Not this year")), actor, program.Id, PreapprovalsAuditSubjectTypes.Program);
    }

    [HumansTheory]
    [InlineData((int)GrantStatus.Open, false)]
    [InlineData((int)GrantStatus.Claimed, false)]
    [InlineData((int)GrantStatus.Open, true)]
    public async Task Revoke_OpenGrant_NotifiesHolder(int statusValue, bool withdrawnReport)
    {
        var status = (GrantStatus)statusValue;
        var program = await SeedProgramAsync();
        var person = SeedUser("Person");
        var reportId = status == GrantStatus.Claimed || withdrawnReport ? Guid.NewGuid() : (Guid?)null;
        var grant = await SeedGrantAsync(program, beneficiary: person, amount: 300m, status: status, expenseReportId: reportId);
        var actor = SeedUser("Manager");

        var result = await NewService().As(Caller, actor).RevokeAsync(program.Id, grant.Id, "Budget cut");

        result.Refusal.Should().BeNull();
        var after = await ReadGrantAsync(grant.Id);
        after.Status.Should().Be(GrantStatus.Revoked);
        after.MaxAmount.Should().Be(300m);
        after.ExpenseReportId.Should().Be(reportId);
        await NotificationResolve.Received(1).ResolveBySourceKeyAsync(PreapprovalsNotificationSources.PreapprovalFileBy, PreapprovalNotices.FileBySourceKey(grant.Id), actor, CancellationToken.None);
        await Notifications.Received(1).SendAsync(PreapprovalsNotificationSources.PreapprovalGrantDecided,
            status == GrantStatus.Claimed ? NotificationClass.Actionable : NotificationClass.Informational, NotificationPriority.Normal,
            Arg.Any<string>(), Arg.Is<IReadOnlyList<Guid>>(r => r.Single() == person), Arg.Is<string?>(b => b!.Contains("Budget cut")),
            status == GrantStatus.Claimed ? $"/Expenses/{reportId}" : $"/Preapprovals/{program.Id}",
            Arg.Any<string?>(), Arg.Any<string?>(), status == GrantStatus.Claimed ? PreapprovalNotices.CorrectionSourceKey(grant.Id, reportId!.Value) : null, Arg.Any<CancellationToken>());
        await Email.Received(1).SendAsync(Arg.Is<EmailMessage>(m => m.TemplateName == "preapproval_revoked"), Arg.Any<CancellationToken>());
        await AuditLog.Received(1).LogAsync(PreapprovalsAuditActions.PreapprovalGrantRevoked, PreapprovalsAuditSubjectTypes.Grant, grant.Id, Arg.Is<string>(s => s.Contains("Budget cut")
            && s.Contains("while held by expense report") == (status == GrantStatus.Claimed)), actor, program.Id, PreapprovalsAuditSubjectTypes.Program);
    }

    [HumansTheory]
    [InlineData((int)GrantStatus.Applied)]
    [InlineData((int)GrantStatus.Consumed)]
    [InlineData((int)GrantStatus.Declined)]
    [InlineData((int)GrantStatus.Revoked)]
    public async Task Revoke_NotOpenOrClaimed_IsRefused(int statusValue)
    {
        var status = (GrantStatus)statusValue;
        var program = await SeedProgramAsync();
        var grant = await SeedGrantAsync(program, status: status);
        var service = NewService();
        (await service.As(Caller, SeedUser()).RevokeAsync(program.Id, grant.Id, null)).Refusal!.Key.Should().Be(PreapprovalErrorKeys.WrongStatus);
        (await service.As(Caller, SeedUser()).ChangeAmountAsync(program.Id, grant.Id, 50m)).Refusal!.Key.Should().Be(PreapprovalErrorKeys.WrongStatus);
    }

    [HumansFact]
    public async Task IssueAndChangeAmount_FormatMemberMessagesInRecipientCulture()
    {
        const string language = CultureCatalog.CanonicalLegalCultureCode;
        using var callerCulture = new CultureScope(CultureCatalog.DefaultCultureCode);
        const decimal oldAmount = 1234.56m;
        const decimal newAmount = 2345.67m;
        var person = SeedUser("Person", language: language);
        var actor = SeedUser("Manager");
        var program = await SeedProgramAsync(kind: ProgramKind.PerGrantAmount, perPerson: null, ceiling: 10000m);
        var service = NewService(TestPreapprovalsEmails.CreateReal());

        var issued = await service.As(Caller, actor).IssueAsync(program.Id, person, oldAmount, "Art");
        issued.Refusal.Should().BeNull();
        (await service.As(Caller, actor).ChangeAmountAsync(program.Id, issued.Value, newAmount)).Refusal.Should().BeNull();

        string oldText;
        string newText;
        string date;
        using (new CultureScope(language))
        {
            oldText = oldAmount.ToEuro();
            newText = newAmount.ToEuro();
            date = program.ClaimBy.ToDate();
        }
        oldText.Should().NotBe(oldAmount.ToEuro());
        var notices = Notifications.ReceivedCalls().Where(c =>
            string.Equals(c.GetMethodInfo().Name, "SendAsync", StringComparison.Ordinal)).ToArray();
        var issuedNotice = (string)notices.Single(c =>
            (NotificationSourceDefinition)c.GetArguments()[0]! == PreapprovalsNotificationSources.PreapprovalFileBy).GetArguments()[5]!;
        var changedNotice = (string)notices.Single(c =>
            (NotificationSourceDefinition)c.GetArguments()[0]! == PreapprovalsNotificationSources.PreapprovalGrantDecided).GetArguments()[5]!;
        var emails = Email.ReceivedCalls().Select(c => (EmailMessage)c.GetArguments()[0]!).ToArray();
        var issuedEmail = WebUtility.HtmlDecode(emails.Single(m =>
            string.Equals(m.TemplateName, "preapproval_issued", StringComparison.Ordinal)).HtmlBody);
        var changedEmail = WebUtility.HtmlDecode(emails.Single(m =>
            string.Equals(m.TemplateName, "preapproval_amount_changed", StringComparison.Ordinal)).HtmlBody);

        using var assertions = new AssertionScope();
        issuedNotice.Should().Contain(oldText).And.Contain(date);
        issuedEmail.Should().Contain(oldText).And.Contain(date);
        changedNotice.Should().Contain(oldText).And.Contain(newText);
        changedEmail.Should().Contain(oldText).And.Contain(newText);
    }

    [HumansTheory]
    [InlineData((int)GrantStatus.Claimed)]
    [InlineData((int)GrantStatus.Open)]
    public async Task ChangeAmount_WithinCeiling_AuditsOldNew(int statusValue)
    {
        var program = await SeedProgramAsync(ceiling: 1000m);
        await SeedGrantAsync(program, amount: 600m);
        var person = SeedUser("Person");
        var status = (GrantStatus)statusValue;
        var grant = await SeedGrantAsync(program, beneficiary: person, amount: 300m, status: status, expenseReportId: Guid.NewGuid());
        var actor = SeedUser("Manager");
        var service = NewService();

        (await service.As(Caller, actor).ChangeAmountAsync(program.Id, grant.Id, 500m)).Refusal!.Key.Should().Be(PreapprovalErrorKeys.CeilingExceeded);
        (await service.As(Caller, actor).ChangeAmountAsync(program.Id, grant.Id, 0m)).Refusal!.Key.Should().Be(PreapprovalErrorKeys.AmountPositive);
        var result = await service.As(Caller, actor).ChangeAmountAsync(program.Id, grant.Id, 400m);

        result.Refusal.Should().BeNull();
        (await ReadGrantAsync(grant.Id)).MaxAmount.Should().Be(400m);
        await AuditLog.Received(1).LogAsync(PreapprovalsAuditActions.PreapprovalGrantAmountChanged, PreapprovalsAuditSubjectTypes.Grant, grant.Id,
            Arg.Is<string>(s => s.Contains("300.00 € → 400.00 €")
                && s.Contains("held by expense report") == (status == GrantStatus.Claimed)), actor, program.Id, PreapprovalsAuditSubjectTypes.Program);
        await Notifications.Received(1).SendAsync(PreapprovalsNotificationSources.PreapprovalGrantDecided, NotificationClass.Informational, NotificationPriority.Normal,
            Arg.Any<string>(), Arg.Is<IReadOnlyList<Guid>>(r => r.Single() == person), Arg.Is<string?>(b => b!.Contains("300.00 €")),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), null, Arg.Any<CancellationToken>());
        await Email.Received(1).SendAsync(Arg.Is<EmailMessage>(m => m.TemplateName == "preapproval_amount_changed"), Arg.Any<CancellationToken>());
    }
}
