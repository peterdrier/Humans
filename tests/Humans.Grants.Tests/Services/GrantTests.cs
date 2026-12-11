using Humans.Grants.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Extensions;
using Humans.Grants.Authorization;
using Humans.Users.Contracts;
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Email.Contracts;
using Humans.Grants.Domain;
using Humans.Grants.Services;
using Humans.Grants.Tests.Infrastructure;
using Humans.Notifications.Contracts;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Humans.Grants.Tests.Services;

/// <summary>Issue, revoke, resend by managers; the source write; expiry; notices and audit.</summary>
public sealed class GrantTests : GrantsTestHarness
{
    [HumansFact]
    public async Task IssueTo_ProgramManager_IsAllowed()
    {
        var manager = SeedUser("Manager");
        var program = await SeedProgramAsync(managers: manager);
        ActAs(manager, admin: false);

        (await NewService().IssueToAsync(program.Id, [SeedUser()], null)).Refusal.Should().BeNull();
    }

    [HumansFact]
    public async Task IssueTo_GrantsAdmin_IsAllowed()
    {
        var grantsAdmin = SeedUser("Grants Admin");
        Roles.HasActiveRoleAsync(grantsAdmin, GrantsRoles.GrantsAdmin, Arg.Any<CancellationToken>()).Returns(true);
        var program = await SeedProgramAsync(managers: SeedUser("Manager"));
        ActAs(grantsAdmin, admin: false);

        (await NewService().IssueToAsync(program.Id, [SeedUser()], null)).Refusal.Should().BeNull();
    }

    [HumansFact]
    public async Task GrantWrites_NonManager_AreDenied()
    {
        var program = await SeedProgramAsync(managers: SeedUser("Manager"));
        var grant = await SeedGrantAsync(program);
        ActAs(SeedUser("Board"), admin: false);
        var service = NewService();

        await FluentActions.Awaiting(() => service.IssueToAsync(program.Id, [SeedUser()], null))
            .Should().ThrowAsync<AccessDeniedException>();
        await FluentActions.Awaiting(() => service.RevokeGrantAsync(program.Id, grant.Id, null))
            .Should().ThrowAsync<AccessDeniedException>();
        await FluentActions.Awaiting(() => service.ResendNoticeAsync(program.Id, grant.Id))
            .Should().ThrowAsync<AccessDeniedException>();
        (await ReadGrantsAsync()).Should().ContainSingle(g => g.RevokedAt == null);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task Issuance_RefusesUnavailableRecipientsBeforeAnyGrantOrNotice(bool source)
    {
        var valid = SeedUser();
        var unavailable = SeedUser();
        Users.GetUserInfoAsync(unavailable, Arg.Any<CancellationToken>())
            .Returns((UserInfo?)null);
        var program = await SeedProgramAsync(issuedBy: source ? GrantIssuer.Source : GrantIssuer.Managers,
            sourceKey: source ? "low-income" : null);
        var actor = SeedUser("Manager");

        if (source)
        {
            ActAs(actor);
            var result = await NewService().IssueAsync("low-income", unavailable, null);
            result.Succeeded.Should().BeFalse();
            result.Refusal.Should().Be(GrantWriteRefusal.RecipientUnavailable);
            result.GrantId.Should().Be(Guid.Empty);
        }
        else
        {
            ActAs(actor);
            var result = await NewService().IssueToAsync(program.Id, [valid, unavailable], null);
            result.Refusal.Should().NotBeNull();
        }

        (await ReadGrantsAsync()).Should().BeEmpty();
        AuditLog.ReceivedCalls().Should().BeEmpty();
        Notifications.ReceivedCalls().Should().BeEmpty();
        Email.ReceivedCalls().Should().BeEmpty();
    }

    private Task ReceivedNoticeAsync(NotificationSourceDefinition source, Guid recipient, int times = 1) =>
        Notifications.Received(times).SendAsync(source, NotificationClass.Informational, NotificationPriority.Normal,
            Arg.Any<string>(), Arg.Is<IReadOnlyList<Guid>>(r => r.SequenceEqual(new[] { recipient })),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<string?>(), Arg.Any<CancellationToken>());

    [HumansFact]
    public async Task IssueTo_LiveHolder_IsSkipped()
    {
        var actor = SeedUser("Manager");
        var holder = SeedUser("Holder");
        var fresh = SeedUser("Fresh");
        var program = await SeedProgramAsync(managers: actor);
        await SeedGrantAsync(program, holder);

        ActAs(actor);
        var result = await NewService().IssueToAsync(program.Id, [holder, fresh, fresh], new LocalDate(2027, 9, 1));

        result.Refusal.Should().BeNull();
        var created = result.Value.Should().ContainSingle().Subject;
        var grant = await ReadGrantAsync(created);
        grant.UserId.Should().Be(fresh);
        grant.ExpiresOn.Should().Be(new LocalDate(2027, 9, 1));
        grant.NotifiedAt.Should().Be(Clock.GetCurrentInstant());
        await AuditLog.Received(1).LogAsync(GrantsAuditActions.GrantIssued, GrantsAuditSubjectTypes.Grant, created,
            Arg.Any<string>(), actor, fresh, AuditSubjectTypes.User);
        await ReceivedNoticeAsync(GrantsNotificationSources.GrantReceived, fresh);
        await Email.Received(1).SendAsync(Arg.Is<EmailMessage>(m => m.RecipientEmail == $"{fresh}@example.org"), Arg.Any<CancellationToken>());
        await Email.Received(1).SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [Xunit.InlineData(false, true, 2028)]
    [Xunit.InlineData(true, true, 2028)]
    [Xunit.InlineData(false, false, 2027)]
    [Xunit.InlineData(true, false, 2027)]
    public async Task GrantAudits_ProgramHasEvent_UseEventYear(
        bool source, bool eventAvailable, int expectedYear)
    {
        var actor = SeedUser("Manager");
        var person = SeedUser("Holder");
        var program = await SeedProgramAsync(source ? GrantIssuer.Source : GrantIssuer.Managers, "low-income");
        await using (var db = OpenContext())
        {
            (await db.Programs.SingleAsync()).EventSettingsId = Event2027.Id;
            await db.SaveChangesAsync();
        }
        var movedEvent = BurnFixtures.Burn(year: 2028) with { Id = Event2027.Id };
        Settings.GetAllEventSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(eventAvailable ? [movedEvent] : []);
        var service = NewService();

        ActAs(actor);
        var grantId = source
            ? (await service.IssueAsync("low-income", person, "app-42")).GrantId
            : (await service.IssueToAsync(program.Id, [person], null)).Value!.Single();
        (await service.ResendNoticeAsync(program.Id, grantId)).Refusal.Should().BeNull();
        if (source)
            (await service.RevokeAsync("low-income", person, "Withdrew")).Succeeded.Should().BeTrue();
        else
            (await service.RevokeGrantAsync(program.Id, grantId, "Withdrew")).Refusal.Should().BeNull();

        foreach (var action in new[] { GrantsAuditActions.GrantIssued, GrantsAuditActions.GrantNoticeResent, GrantsAuditActions.GrantRevoked })
            await AuditLog.Received(1).LogAsync(action, GrantsAuditSubjectTypes.Grant, grantId,
                Arg.Is<string>(d => d.Contains($"({expectedYear})", StringComparison.Ordinal)),
                actor, person, AuditSubjectTypes.User);
    }

    [HumansFact]
    public async Task IssueTo_ClosedOrSourceProgram_IsRefused()
    {
        var closed = await SeedProgramAsync(status: GrantProgramStatus.Closed);
        var source = await SeedProgramAsync(GrantIssuer.Source);
        var service = NewService();

        ActAs(SeedUser());
        (await service.IssueToAsync(closed.Id, [SeedUser()], null)).Refusal.Should().NotBeNull();
        ActAs(SeedUser());
        (await service.IssueToAsync(source.Id, [SeedUser()], null)).Refusal.Should().NotBeNull();
        (await ReadGrantsAsync()).Should().BeEmpty();
    }

    [HumansFact]
    public async Task IssueTo_MergedAliases_IssueOneGrant()
    {
        var archived = SeedUser("Archived");
        var survivor = SeedUser("Survivor", mergedIds: [archived]);
        AliasMergedId(archived, survivor);
        var actor = SeedUser("Manager");
        var program = await SeedProgramAsync();
        var service = NewService();

        ActAs(actor);
        var first = await service.IssueToAsync(program.Id, [archived, survivor], null);
        var retry = await service.IssueToAsync(program.Id, [archived], null);

        first.Value.Should().ContainSingle();
        retry.Value.Should().BeEmpty();
        (await ReadGrantsAsync()).Should().ContainSingle().Which.UserId.Should().Be(survivor);
        await ReceivedNoticeAsync(GrantsNotificationSources.GrantReceived, survivor);
        await Email.Received(1).SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task IssueTo_GrantUnderMergedId_CountsAsHeld()
    {
        var archived = SeedUser("Archived");
        var survivor = SeedUser("Survivor", mergedIds: [archived]);
        AliasMergedId(archived, survivor);
        var program = await SeedProgramAsync();
        var held = await SeedGrantAsync(program, archived);

        ActAs(SeedUser());
        var result = await NewService().IssueToAsync(program.Id, [survivor, archived], null);

        result.Value.Should().BeEmpty();
        (await ReadGrantsAsync()).Should().ContainSingle().Which.Id.Should().Be(held.Id);
        AuditLog.ReceivedCalls().Should().BeEmpty();
        Email.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task SourceWrite_MergedAlias_IssuesToSurvivor()
    {
        var archived = SeedUser("Archived");
        var survivor = SeedUser("Survivor", mergedIds: [archived]);
        AliasMergedId(archived, survivor);
        var actor = SeedUser("Admin");
        await SeedProgramAsync(GrantIssuer.Source, "low-income");
        ActAs(actor);
        var service = NewService();

        var first = await service.IssueAsync("low-income", archived, "app-42");
        var retry = await service.IssueAsync("low-income", survivor, "app-43");

        first.Succeeded.Should().BeTrue();
        retry.Should().Be(first);
        (await ReadGrantsAsync()).Should().ContainSingle().Which.UserId.Should().Be(survivor);
        await ReceivedNoticeAsync(GrantsNotificationSources.GrantReceived, survivor);
        (await service.RevokeAsync("low-income", archived, "Withdrew")).Revoked.Should().BeTrue();
        (await ReadGrantAsync(first.GrantId)).RevokeReason.Should().Be("Withdrew");
        await ReceivedNoticeAsync(GrantsNotificationSources.GrantRevoked, survivor);
    }

    [HumansFact]
    public async Task SourceWrite_GrantUnderMergedId_IsFound()
    {
        var archived = SeedUser("Archived");
        var survivor = SeedUser("Survivor", mergedIds: [archived]);
        AliasMergedId(archived, survivor);
        var actor = SeedUser("Admin");
        var program = await SeedProgramAsync(GrantIssuer.Source, "low-income");
        var held = await SeedGrantAsync(program, archived);
        ActAs(actor);
        var service = NewService();

        var issue = await service.IssueAsync("low-income", survivor, null);

        issue.GrantId.Should().Be(held.Id);
        Email.ReceivedCalls().Should().BeEmpty();
        (await service.RevokeAsync("low-income", survivor, "Withdrew")).Revoked.Should().BeTrue();
        (await ReadGrantAsync(held.Id)).RevokeReason.Should().Be("Withdrew");
        (await ReadGrantsAsync()).Should().ContainSingle();
    }

    [HumansFact]
    public async Task IssueTo_AfterRevoke_IssuesAgain()
    {
        var person = SeedUser();
        var program = await SeedProgramAsync();
        await SeedGrantAsync(program, person, revoked: true);

        ActAs(SeedUser());
        var result = await NewService().IssueToAsync(program.Id, [person], null);

        result.Value.Should().ContainSingle();
        (await ReadGrantsAsync()).Should().HaveCount(2);
    }

    [HumansFact]
    public async Task Revoke_LiveGrant_RecordsWhoWhenWhy()
    {
        var actor = SeedUser("Manager");
        var person = SeedUser("Holder");
        var program = await SeedProgramAsync();
        var grant = await SeedGrantAsync(program, person);
        var service = NewService();

        ActAs(actor);
        (await service.RevokeGrantAsync(program.Id, grant.Id, " Left the crew ")).Refusal.Should().BeNull();
        (await service.RevokeGrantAsync(program.Id, grant.Id, null)).Refusal.Should().NotBeNull();

        var saved = await ReadGrantAsync(grant.Id);
        saved.RevokedAt.Should().Be(Clock.GetCurrentInstant());
        saved.RevokedByUserId.Should().Be(actor);
        saved.RevokeReason.Should().Be("Left the crew");
        await AuditLog.Received(1).LogAsync(GrantsAuditActions.GrantRevoked, GrantsAuditSubjectTypes.Grant, grant.Id,
            Arg.Any<string>(), actor, person, AuditSubjectTypes.User);
        await ReceivedNoticeAsync(GrantsNotificationSources.GrantRevoked, person);
        await Email.Received(1).SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [Xunit.InlineData(false, false)]
    [Xunit.InlineData(false, true)]
    [Xunit.InlineData(true, false)]
    [Xunit.InlineData(true, true)]
    public async Task ManualMutation_ForeignGrant_IsRefused(bool resend, bool missingGrant)
    {
        var actor = SeedUser("Manager");
        var routedProgram = await SeedProgramAsync(name: "A", managers: actor);
        var grant = await SeedGrantAsync(await SeedProgramAsync(name: "B"));
        var targetId = missingGrant ? Guid.NewGuid() : grant.Id;
        Clock.Advance(Duration.FromDays(2));
        var service = NewService();

        ActAs(actor);
        var result = resend
            ? await service.ResendNoticeAsync(routedProgram.Id, targetId)
            : await service.RevokeGrantAsync(routedProgram.Id, targetId, "Wrong program");

        result.NotFound.Should().BeTrue();
        result.Refusal.Should().NotBeNull();
        var saved = await ReadGrantAsync(grant.Id);
        saved.RevokedAt.Should().BeNull();
        saved.RevokedByUserId.Should().BeNull();
        saved.RevokeReason.Should().BeNull();
        saved.NotifiedAt.Should().Be(grant.NotifiedAt);
        AuditLog.ReceivedCalls().Should().BeEmpty();
        Notifications.ReceivedCalls().Should().BeEmpty();
        Email.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task Resend_LiveGrant_SendsAgain()
    {
        var actor = SeedUser("Manager");
        var person = SeedUser();
        var program = await SeedProgramAsync();
        var live = await SeedGrantAsync(program, person);
        var revoked = await SeedGrantAsync(program, SeedUser(), revoked: true);
        Clock.Advance(Duration.FromDays(2));
        var service = NewService();

        ActAs(actor);
        (await service.ResendNoticeAsync(program.Id, live.Id)).Refusal.Should().BeNull();
        (await service.ResendNoticeAsync(program.Id, revoked.Id)).Refusal.Should().NotBeNull();

        (await ReadGrantAsync(live.Id)).NotifiedAt.Should().Be(Clock.GetCurrentInstant());
        await AuditLog.Received(1).LogAsync(GrantsAuditActions.GrantNoticeResent, GrantsAuditSubjectTypes.Grant, live.Id,
            Arg.Any<string>(), actor, person, AuditSubjectTypes.User);
        await ReceivedNoticeAsync(GrantsNotificationSources.GrantReceived, person);
    }

    [HumansFact]
    public async Task Resend_UnavailableRecipient_PreservesNotificationStamp()
    {
        var person = SeedUser();
        var program = await SeedProgramAsync();
        var grant = await SeedGrantAsync(program, person);
        Users.GetUserInfoAsync(person, Arg.Any<CancellationToken>())
            .Returns((UserInfo?)null);
        Clock.Advance(Duration.FromDays(2));

        ActAs(SeedUser("Manager"));
        var result = await NewService().ResendNoticeAsync(program.Id, grant.Id);

        result.Refusal.Should().NotBeNull();
        (await ReadGrantAsync(grant.Id)).NotifiedAt.Should().Be(grant.NotifiedAt);
        AuditLog.ReceivedCalls().Should().BeEmpty();
        Notifications.ReceivedCalls().Should().BeEmpty();
        Email.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task IssueTo_NoticeFails_GrantStands()
    {
        var person = SeedUser();
        var program = await SeedProgramAsync();
        Email.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("smtp down"));

        ActAs(SeedUser());
        var result = await NewService().IssueToAsync(program.Id, [person], null);

        result.Refusal.Should().BeNull();
        (await ReadGrantsAsync()).Should().ContainSingle();
        Logger.Entries.Should().Contain(e => e.Exception is InvalidOperationException);
        await ReceivedNoticeAsync(GrantsNotificationSources.GrantReceived, person);
    }

    [HumansFact]
    public async Task InAppNoticeFailure_StillSendsTheEmail()
    {
        var person = SeedUser();
        var program = await SeedProgramAsync();
        Notifications.SendAsync(Arg.Any<NotificationSourceDefinition>(), Arg.Any<NotificationClass>(), Arg.Any<NotificationPriority>(),
                Arg.Any<string>(), Arg.Any<IReadOnlyList<Guid>>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("inbox down"));

        ActAs(SeedUser());
        var result = await NewService().IssueToAsync(program.Id, [person], null);

        result.Refusal.Should().BeNull();
        Logger.Entries.Should().Contain(e => e.Exception is InvalidOperationException);
        await Email.Received(1).SendAsync(Arg.Is<EmailMessage>(m => m.RecipientEmail == $"{person}@example.org"), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task EmailFailure_StillSendsTheInAppNotice()
    {
        var person = SeedUser();
        var program = await SeedProgramAsync();
        Email.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("smtp down"));

        ActAs(SeedUser());
        var result = await NewService().IssueToAsync(program.Id, [person], null);

        result.Refusal.Should().BeNull();
        Logger.Entries.Should().Contain(e => e.Exception is InvalidOperationException);
        await Notifications.Received(1).SendAsync(Arg.Any<NotificationSourceDefinition>(), Arg.Any<NotificationClass>(),
            Arg.Any<NotificationPriority>(), Arg.Any<string>(), Arg.Is<IReadOnlyList<Guid>>(r => r.Contains(person)),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(),
            Arg.Any<CancellationToken>());
    }

    public static Xunit.TheoryData<string, string> RecipientLanguages()
    {
        var data = new Xunit.TheoryData<string, string>
        {
            { "unsupported", CultureCatalog.DefaultCultureCode },
            { "", CultureCatalog.DefaultCultureCode },
        };
        foreach (var code in CultureCatalog.SupportedCultureCodes)
            data.Add(code, code);
        return data;
    }

    [HumansTheory]
    [Xunit.MemberData(nameof(RecipientLanguages))]
    public async Task Resend_RecipientLookupFailure_UsesRecoveredRecipientMetadata(string language, string expectedCulture)
    {
        var person = Guid.NewGuid();
        var survivor = SeedUser("Ana", language: language, mergedIds: [person]);
        var actor = SeedUser("Manager");
        var program = await SeedProgramAsync();
        var grant = await SeedGrantAsync(program, person);
        var snapshot = await Users.GetUserInfoAsync(survivor);
        var failure = new IOException("recipient lookup unavailable");
        var lookups = 0;
        Users.GetUserInfoAsync(person, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            if (++lookups == 1) throw failure;
            return new ValueTask<UserInfo?>(snapshot);
        });

        ActAs(actor);
        var result = await NewService().ResendNoticeAsync(program.Id, grant.Id);

        result.Refusal.Should().BeNull();
        (await ReadGrantAsync(grant.Id)).NotifiedAt.Should().Be(Clock.GetCurrentInstant());
        Logger.Entries.Should().Contain(e => e.Exception == failure);
        await ReceivedNoticeAsync(GrantsNotificationSources.GrantReceived, person);
        await Email.Received(1).SendAsync(
            Arg.Is<EmailMessage>(m => string.Equals(m.RecipientEmail, $"{survivor}@example.org", StringComparison.Ordinal)
                && m.UserId == survivor && string.Equals(m.RecipientName, "Ana", StringComparison.Ordinal)
                && string.Equals(m.Culture, expectedCulture, StringComparison.Ordinal)), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SourceIssue_SamePersonTwice_IssuesOnce()
    {
        var person = SeedUser();
        var actor = SeedUser("Admin");
        await SeedProgramAsync(GrantIssuer.Source, "low-income", status: GrantProgramStatus.Closed, name: "Last year");
        var program = await SeedProgramAsync(GrantIssuer.Source, "low-income");
        ActAs(actor);
        var service = NewService();

        var first = await service.IssueAsync("low-income", person, "app-42");
        var second = await service.IssueAsync("low-income", person, "app-43");

        first.Succeeded.Should().BeTrue();
        second.Should().Be(first);
        var grant = (await ReadGrantsAsync()).Should().ContainSingle().Subject;
        first.GrantId.Should().Be(grant.Id);
        grant.ProgramId.Should().Be(program.Id);
        grant.SourceRef.Should().Be("app-42");
        grant.IssuedByUserId.Should().Be(actor);
        await Email.Received(1).SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task SourceIssue_WithoutSourceRef_StoresNone()
    {
        await SeedProgramAsync(GrantIssuer.Source, "low-income");

        ActAs(SeedUser());
        await NewService().IssueAsync("low-income", SeedUser(), null);

        (await ReadGrantsAsync()).Should().ContainSingle().Which.SourceRef.Should().BeNull();
    }

    [HumansFact]
    public async Task SourceWrite_RefusesAKeyWithNoOpenProgram()
    {
        await SeedProgramAsync(GrantIssuer.Source, "low-income");
        await SeedProgramAsync(GrantIssuer.Source, "workers", status: GrantProgramStatus.Closed);
        await SeedProgramAsync();
        var service = NewService();

        foreach (var key in new[] { "workers", "nobody" })
        {
            var issue = await service.IssueAsync(key, SeedUser(), null);
            issue.Succeeded.Should().BeFalse();
            issue.Refusal.Should().Be(GrantWriteRefusal.NoOpenProgram);
            var revoke = await service.RevokeAsync(key, SeedUser(), null);
            revoke.Succeeded.Should().BeFalse();
            revoke.Refusal.Should().Be(GrantWriteRefusal.NoOpenProgram);
        }
        (await ReadGrantsAsync()).Should().BeEmpty();
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task SourceWrite_OverlongInputReturnsRefusalBeforeMutation(bool revoke)
    {
        var person = SeedUser();
        var program = await SeedProgramAsync(GrantIssuer.Source, "low-income");
        var grant = await SeedGrantAsync(program, person);
        var service = NewService();

        if (revoke)
        {
            var result = await service.RevokeAsync("low-income", person, new string('x', 501));
            result.Succeeded.Should().BeFalse();
            result.Refusal.Should().Be(GrantWriteRefusal.ReasonTooLong);
        }
        else
        {
            var result = await service.IssueAsync("low-income", SeedUser(), new string('x', 129));
            result.Succeeded.Should().BeFalse();
            result.Refusal.Should().Be(GrantWriteRefusal.SourceReferenceTooLong);
        }

        (await ReadGrantsAsync()).Should().ContainSingle();
        (await ReadGrantAsync(grant.Id)).RevokedAt.Should().BeNull();
        Email.ReceivedCalls().Should().BeEmpty();
        Notifications.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task SourceRevoke_RevokesTheLiveGrant_FalseWithout()
    {
        var person = SeedUser();
        var program = await SeedProgramAsync(GrantIssuer.Source, "low-income");
        var grant = await SeedGrantAsync(program, person);
        var service = NewService();

        ActAs(SeedUser());
        (await service.RevokeAsync("low-income", SeedUser(), null)).Should().Be(new GrantRevokeResult(false));
        (await service.RevokeAsync("low-income", person, "Withdrew")).Should().Be(new GrantRevokeResult(true));

        (await ReadGrantAsync(grant.Id)).RevokeReason.Should().Be("Withdrew");
        await ReceivedNoticeAsync(GrantsNotificationSources.GrantRevoked, person);
    }

    [HumansFact]
    public async Task SourceWrite_NonManager_IsDenied()
    {
        var person = SeedUser();
        var program = await SeedProgramAsync(GrantIssuer.Source, "low-income");
        await SeedGrantAsync(program, person);
        var service = NewService();
        ActAs(SeedUser(), admin: false);

        await FluentActions.Awaiting(() => service.IssueAsync("low-income", SeedUser(), null))
            .Should().ThrowAsync<AccessDeniedException>();
        await FluentActions.Awaiting(() => service.RevokeAsync("low-income", person, null))
            .Should().ThrowAsync<AccessDeniedException>();
        (await ReadGrantsAsync()).Should().ContainSingle().Which.RevokedAt.Should().BeNull();
    }

    [HumansFact]
    public async Task State_RevokedWinsOverExpired()
    {
        var person = SeedUser();
        await SeedGrantAsync(await SeedProgramAsync(), person, expiresOn: Today.PlusDays(-1), revoked: true);

        var grant = (await NewService().GetGrantsForUserAsync(person)).Single();

        grant.State(Today).Should().Be(GrantState.Revoked);
    }

    [HumansFact]
    public async Task State_GrantDateOverridesProgramDate_ExpiresTheDayAfter()
    {
        var person = SeedUser();
        var program = await SeedProgramAsync(expiresOn: Today);
        await SeedGrantAsync(program, person);
        await SeedGrantAsync(await SeedProgramAsync(name: "Other", expiresOn: Today), person, expiresOn: Today.PlusDays(10));
        var service = NewService();

        var grants = await service.GetGrantsForUserAsync(person);
        grants.Select(g => g.State(Today)).Should().AllBeEquivalentTo(GrantState.Active);
        grants.Single(g => string.Equals(g.ProgramName, "Other", StringComparison.Ordinal)).ExpiresOn.Should().Be(Today.PlusDays(10));

        SetToday(Today.PlusDays(1));
        service.Today.Should().Be(Today.PlusDays(1));
        grants.Single(g => string.Equals(g.ProgramName, "Build crew 2027", StringComparison.Ordinal)).State(service.Today).Should().Be(GrantState.Expired);
        grants.Single(g => string.Equals(g.ProgramName, "Other", StringComparison.Ordinal)).State(service.Today).Should().Be(GrantState.Active);
    }
}
