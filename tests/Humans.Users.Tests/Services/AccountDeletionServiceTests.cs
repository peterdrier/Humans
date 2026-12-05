using System.Transactions;
using Humans.Base.Extensions;
using Humans.Users.Data;
using Humans.Auth.Contracts;
using Humans.Users.Services;
using Humans.Users.Tests.Infrastructure;
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Email.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Users.Contracts;
using Humans.Teams.Contracts;
using Humans.Tickets.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NodaTime.Testing;
using Microsoft.Extensions.Hosting;
using NSubstitute;

namespace Humans.Users.Tests.Services;

public class AccountDeletionServiceTests
{
    private readonly IUserManagement _userService = Substitute.For<IUserManagement>();
    private readonly IUserEmailService _userEmailService = Substitute.For<IUserEmailService>();
    private readonly ITeamWrite _teamService = Substitute.For<ITeamWrite>();
    private readonly ISystemRoleWrite _systemRoleService = Substitute.For<ISystemRoleWrite>();
    private readonly IGdprService _gdprService = Substitute.For<IGdprService>();
    private readonly ITicketService _ticketQueryService = Substitute.For<ITicketService>();
    private readonly IUserInfoSliceRefresher _userInfoRefresher = Substitute.For<IUserInfoSliceRefresher>();
    private readonly IAuditLogService _auditLogService = Substitute.For<IAuditLogService>();
    private readonly IEmailService _emailService = Substitute.For<IEmailService>();
    private readonly UsersEmails _emailMessages = TestUsersEmails.Create();
    private readonly FakeClock _clock = new(Instant.FromUtc(2026, 3, 14, 12, 0));
    private readonly IHostEnvironment _environment = Substitute.For<IHostEnvironment>();
    private readonly AccountDeletionService _service;

    public AccountDeletionServiceTests()
    {
        _userService.SetDeletionPendingAsync(Arg.Any<Guid>(), Arg.Any<Instant>(), Arg.Any<Instant>(),
                Arg.Any<Instant?>(), Arg.Any<CancellationToken>()).Returns(true);
        _ticketQueryService.GetUserTicketHoldingsAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new UserTicketHoldings(0, []));
        _service = new AccountDeletionService(
            _userService,
            _userEmailService,
            _teamService,
            _systemRoleService,
            _gdprService,
            _ticketQueryService,
            _userInfoRefresher,
            _auditLogService,
            _emailService,
            _emailMessages,
            _clock,
            _environment,
            NullLogger<AccountDeletionService>.Instance);
    }

    [HumansFact]
    public async Task Shutdown_DetachedRefreshCancellationAfterErasureRemainsAFault()
    {
        using var shutdown = new CancellationTokenSource();
        var userId = Guid.NewGuid();
        _userService.GetRawUserInfoAsync(userId, shutdown.Token).Returns(MakeUser(userId));
        var failure = new OperationCanceledException("Cache refresh stopped");
        _userInfoRefresher.RefreshAsync(userId, CancellationToken.None, Arg.Any<string>(), Arg.Any<string>())
            .Returns(async _ => { await shutdown.CancelAsync(); throw failure; });

        var error = await Xunit.Record.ExceptionAsync(() => _service.AnonymizeExpiredAccountAsync(userId, shutdown.Token));

        error.Should().BeOfType<InvalidOperationException>().Which.InnerException.Should().BeSameAs(failure);
        await _gdprService.Received(1).EraseForUserAsync(userId, shutdown.Token);
    }

    [HumansFact]
    public async Task RequestDeletionAsync_UnknownUser_ReturnsNotFound()
    {
        var userId = Guid.NewGuid();
        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns((UserInfo?)null);

        var result = await _service.RequestDeletionAsync(userId, ct: Xunit.TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorKey.Should().Be("NotFound");
        await _teamService.DidNotReceiveWithAnyArgs()
            .RevokeAllMembershipsAsync(Guid.Empty, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task RequestDeletionAsync_AlreadyPending_ReturnsAlreadyPending()
    {
        var userId = Guid.NewGuid();
        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(MakeUser(userId, deletionPending: true));

        var result = await _service.RequestDeletionAsync(userId, ct: Xunit.TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorKey.Should().Be("AlreadyPending");
        await _teamService.DidNotReceiveWithAnyArgs()
            .RevokeAllMembershipsAsync(Guid.Empty, Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [Xunit.InlineData("en", "en")]
    [Xunit.InlineData("es", "es")]
    [Xunit.InlineData("", "en")]
    [Xunit.InlineData(" ", "en")]
    [Xunit.InlineData("not a culture!", "en")]
    [Xunit.InlineData("fr-FR", "en")]
    public async Task RequestDeletionAsync_Valid_SetsDeletionPending(string language, string expectedCulture)
    {
        using var actorCulture = new CultureScope("fr");
        var userId = Guid.NewGuid();
        var user = MakeUser(userId, preferredLanguage: language);
        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(user);
        _teamService.RevokeAllMembershipsAsync(userId, Arg.Any<CancellationToken>()).Returns(3);
        _systemRoleService.RevokeAllActiveAsync(userId, Arg.Any<CancellationToken>()).Returns(1);
        _userEmailService.GetNotificationTargetEmailsAsync(
                Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(userId)),
                Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, string>());

        var result = await _service.RequestDeletionAsync(userId, ct: Xunit.TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue();

        var expectedScheduledFor = _clock.GetCurrentInstant().Plus(Duration.FromDays(DeletionGracePeriod.Days));
        await _userService.Received(1).SetDeletionPendingAsync(
            userId, _clock.GetCurrentInstant(), expectedScheduledFor,
            Arg.Any<Instant?>(), Arg.Any<CancellationToken>());

        await _teamService.Received(1).RevokeAllMembershipsAsync(userId, Arg.Any<CancellationToken>());
        await _systemRoleService.Received(1).RevokeAllActiveAsync(userId, Arg.Any<CancellationToken>());

        await _auditLogService.Received(1).LogAsync(
            UsersAuditActions.MembershipsRevokedOnDeletionRequest, nameof(User), userId,
            Arg.Is<string>(s => s.Contains("3") && s.Contains("1")),
            userId,
            Arg.Any<Guid?>(), Arg.Any<string?>());

        // The builder is sealed with no interface, so the sent message is the assertion surface.
        await _emailService.Received(1).SendAsync(
            Arg.Is<EmailMessage>(m => m.TemplateName == "deletion_requested"
                && m.RecipientEmail == user.Email! && m.RecipientName == user.BurnerName
                && m.Subject.EndsWith($"#{expectedCulture}", StringComparison.Ordinal)),
            Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task RequestDeletionAsync_RevocationFailure_AbortsBeforeRefreshingUser(bool rolesFail)
    {
        var userId = Guid.NewGuid();
        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(MakeUser(userId));
        Transaction? transaction = null;
        _teamService.RevokeAllMembershipsAsync(userId, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                transaction = Transaction.Current?.Clone();
                return rolesFail ? Task.FromResult(1) : Task.FromException<int>(new IOException("Membership write failed"));
            });
        _systemRoleService.RevokeAllActiveAsync(userId, Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException<int>(new IOException("Role write failed")));
        var refreshedAfterRollback = false;
        _userInfoRefresher.RefreshAsync(userId, Arg.Any<CancellationToken>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(_ =>
            {
                refreshedAfterRollback = Transaction.Current is null
                    && transaction?.TransactionInformation.Status == TransactionStatus.Aborted;
                return Task.CompletedTask;
            });

        var act = () => _service.RequestDeletionAsync(userId, ct: Xunit.TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<IOException>();
        using (transaction)
        {
            transaction.Should().NotBeNull();
            transaction!.TransactionInformation.Status.Should().Be(TransactionStatus.Aborted);
            refreshedAfterRollback.Should().BeTrue();
        }
        _auditLogService.ReceivedCalls().Should().BeEmpty();
        _emailService.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task RequestDeletionAsync_Valid_CommitsMarkerWithRevocations()
    {
        var userId = Guid.NewGuid();
        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(MakeUser(userId));
        Transaction? transaction = null;
        var transactionIds = new List<string?>();
        _userService.SetDeletionPendingAsync(userId, Arg.Any<Instant>(), Arg.Any<Instant>(),
                Arg.Any<Instant?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                transaction = Transaction.Current?.Clone();
                transactionIds.Add(Transaction.Current?.TransactionInformation.LocalIdentifier);
                return Task.FromResult(true);
            });
        _teamService.RevokeAllMembershipsAsync(userId, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                transactionIds.Add(Transaction.Current?.TransactionInformation.LocalIdentifier);
                return Task.FromResult(1);
            });
        _systemRoleService.RevokeAllActiveAsync(userId, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                transactionIds.Add(Transaction.Current?.TransactionInformation.LocalIdentifier);
                return Task.FromResult(1);
            });

        var auditAfterCommit = false;
        _auditLogService.LogAsync(UsersAuditActions.MembershipsRevokedOnDeletionRequest, nameof(User), userId,
            Arg.Any<string>(), userId).Returns(_ =>
        {
            auditAfterCommit = Transaction.Current is null
                && transaction?.TransactionInformation.Status == TransactionStatus.Committed;
            return Task.CompletedTask;
        });

        var result = await _service.RequestDeletionAsync(userId, ct: Xunit.TestContext.Current.CancellationToken);

        using (transaction)
        {
            result.Success.Should().BeTrue();
            auditAfterCommit.Should().BeTrue();
            transaction.Should().NotBeNull();
            transaction!.TransactionInformation.Status.Should().Be(TransactionStatus.Committed);
            transactionIds.Should().HaveCount(3).And.OnlyContain(id => string.Equals(id, transaction.TransactionInformation.LocalIdentifier, StringComparison.Ordinal));
        }
    }

    [HumansFact]
    public async Task RequestDeletionAsync_MarkerNotWritten_RefusesBeforeRevokingAccess()
    {
        var userId = Guid.NewGuid();
        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(MakeUser(userId));
        _userService.SetDeletionPendingAsync(userId, Arg.Any<Instant>(), Arg.Any<Instant>(),
            Arg.Any<Instant?>(), Arg.Any<CancellationToken>()).Returns(false);

        var result = await _service.RequestDeletionAsync(userId, ct: Xunit.TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorKey.Should().Be("NotFound");
        _teamService.ReceivedCalls().Should().BeEmpty();
        _systemRoleService.ReceivedCalls().Should().BeEmpty();
        _auditLogService.ReceivedCalls().Should().BeEmpty();
        _emailService.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [Xunit.InlineData("")]
    [Xunit.InlineData(" \t ")]
    public async Task RequestDeletionAsync_BlankFallbackEmail_SkipsConfirmationAfterCommitting(string address)
    {
        var userId = Guid.NewGuid();
        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(MakeUser(userId, email: address));
        _userEmailService.GetNotificationTargetEmailsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, string>());

        var result = await _service.RequestDeletionAsync(userId, ct: Xunit.TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue();
        await _userService.Received(1).SetDeletionPendingAsync(userId, Arg.Any<Instant>(), Arg.Any<Instant>(),
            Arg.Any<Instant?>(), Arg.Any<CancellationToken>());
        await _teamService.Received(1).RevokeAllMembershipsAsync(userId, Arg.Any<CancellationToken>());
        await _systemRoleService.Received(1).RevokeAllActiveAsync(userId, Arg.Any<CancellationToken>());
        await _auditLogService.Received(1).LogAsync(UsersAuditActions.MembershipsRevokedOnDeletionRequest,
            nameof(User), userId, Arg.Any<string>(), userId, Arg.Any<Guid?>(), Arg.Any<string?>());
        await _emailService.DidNotReceiveWithAnyArgs().SendAsync(default!);
    }

    [HumansFact]
    public async Task RequestDeletionAsync_OnBehalf_AuditsAdminAsActor()
    {
        var userId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(MakeUser(userId));
        _userService.SetDeletionPendingAsync(userId, Arg.Any<Instant>(), Arg.Any<Instant>(),
                Arg.Any<Instant?>(), Arg.Any<CancellationToken>())
            .Returns(true);

        var result = await _service.RequestDeletionAsync(userId, adminId, Xunit.TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue();
        result.EffectiveDeletionDate.Should().Be(_clock.GetCurrentInstant().Plus(Duration.FromDays(DeletionGracePeriod.Days)));
        await _auditLogService.Received(1).LogAsync(UsersAuditActions.MembershipsRevokedOnDeletionRequest,
            nameof(User), userId, Arg.Any<string>(), adminId, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task RequestDeletionAsync_ConfirmationFailureStillReportsTheCommittedRequest(bool lookupFails)
    {
        var userId = Guid.NewGuid();
        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(MakeUser(userId));
        Transaction? transaction = null;
        _userService.SetDeletionPendingAsync(userId, Arg.Any<Instant>(), Arg.Any<Instant>(),
                Arg.Any<Instant?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                transaction = Transaction.Current?.Clone();
                return true;
            });
        var failure = new InvalidOperationException("Confirmation dependency unavailable");
        if (lookupFails)
            _userEmailService.GetNotificationTargetEmailsAsync(
                    Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromException<IReadOnlyDictionary<Guid, string>>(failure));
        else
            _emailService.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromException(failure));

        var result = await _service.RequestDeletionAsync(userId, ct: Xunit.TestContext.Current.CancellationToken);

        using (transaction)
        {
            result.Success.Should().BeTrue();
            result.EffectiveDeletionDate.Should().Be(_clock.GetCurrentInstant().Plus(Duration.FromDays(DeletionGracePeriod.Days)));
            transaction.Should().NotBeNull();
            transaction!.TransactionInformation.Status.Should().Be(TransactionStatus.Committed);
        }
        await _teamService.Received(1).RevokeAllMembershipsAsync(userId, Arg.Any<CancellationToken>());
        await _systemRoleService.Received(1).RevokeAllActiveAsync(userId, Arg.Any<CancellationToken>());
        await _auditLogService.Received(1).LogAsync(
            UsersAuditActions.MembershipsRevokedOnDeletionRequest, nameof(User), userId,
            Arg.Any<string>(), userId, Arg.Any<Guid?>(), Arg.Any<string?>());
        await _userEmailService.Received(1).GetNotificationTargetEmailsAsync(
            Arg.Any<IReadOnlyCollection<Guid>>(), CancellationToken.None);
        if (!lookupFails)
            await _emailService.Received(1).SendAsync(Arg.Any<EmailMessage>(), CancellationToken.None);
    }

    [HumansFact]
    public async Task RequestDeletionAsync_PrefersVerifiedNotificationEmailOverUserEmail()
    {
        var userId = Guid.NewGuid();
        var user = MakeUser(userId, email: "primary@example.com");
        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(user);
        _userEmailService.GetNotificationTargetEmailsAsync(
                Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(userId)),
                Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, string> { [userId] = "notif@example.com" });

        await _service.RequestDeletionAsync(userId, ct: Xunit.TestContext.Current.CancellationToken);

        await _emailService.Received(1).SendAsync(
            Arg.Is<EmailMessage>(m => m.TemplateName == "deletion_requested"
                && m.RecipientEmail == "notif@example.com" && m.RecipientName == user.BurnerName),
            Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [Xunit.InlineData(10)]
    [Xunit.InlineData(30)]
    [Xunit.InlineData(60)]
    public async Task RequestDeletionAsync_TicketHolder_ReportsLaterDate(int holdDays)
    {
        var userId = Guid.NewGuid();
        var user = MakeUser(userId);
        var holdDate = _clock.GetCurrentInstant().Plus(Duration.FromDays(holdDays));
        var effectiveDate = _clock.GetCurrentInstant().Plus(Duration.FromDays(Math.Max(DeletionGracePeriod.Days, holdDays)));
        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(user);
        _ticketQueryService.GetUserTicketHoldingsAsync(userId, Arg.Any<CancellationToken>())
            .Returns(new UserTicketHoldings(
                1,
                [],
                HasCurrentEventTicket: true,
                PostEventHoldDate: holdDate));
        _userEmailService.GetNotificationTargetEmailsAsync(
                Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, string>());

        var result = await _service.RequestDeletionAsync(userId, ct: Xunit.TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue();
        result.IsHeldForTicket.Should().BeTrue();
        result.EffectiveDeletionDate.Should().Be(effectiveDate);

        using var recipientCulture = new CultureScope("en");
        var expectedDate = effectiveDate.InUtc().Date.ToDate();
        await _emailService.Received(1).SendAsync(
            Arg.Is<EmailMessage>(m => m.TemplateName == "deletion_requested"
                && m.HtmlBody.Contains($"<p>{expectedDate}</p>", StringComparison.Ordinal)),
            Arg.Any<CancellationToken>());

        await _userService.Received(1).SetDeletionPendingAsync(
            userId,
            _clock.GetCurrentInstant(),
            _clock.GetCurrentInstant().Plus(Duration.FromDays(DeletionGracePeriod.Days)),
            holdDate,
            Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CancelDeletionAsync_PendingDeletion_ClearsViaUserService()
    {
        var userId = Guid.NewGuid();
        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(MakeUser(userId, deletionPending: true));

        var result = await _service.CancelDeletionAsync(userId, Xunit.TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue();
        await _userService.Received(1).ClearDeletionAsync(userId, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CancelDeletionAsync_NoPendingDeletion_ReturnsNoDeletionPending()
    {
        var userId = Guid.NewGuid();
        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(MakeUser(userId));

        var result = await _service.CancelDeletionAsync(userId, Xunit.TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorKey.Should().Be("NoDeletionPending");
        await _userService.DidNotReceiveWithAnyArgs().ClearDeletionAsync(Guid.Empty, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task CancelDeletionAsync_UnknownUser_ReturnsNotFound()
    {
        var userId = Guid.NewGuid();
        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns((UserInfo?)null);

        var result = await _service.CancelDeletionAsync(userId, Xunit.TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorKey.Should().Be("NotFound");
        await _userService.DidNotReceiveWithAnyArgs().ClearDeletionAsync(Guid.Empty, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task PurgeAsync_UnknownUser_ReturnsNotFound()
    {
        var userId = Guid.NewGuid();
        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns((UserInfo?)null);

        var result = await _service.PurgeAsync(userId, ct: Xunit.TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorKey.Should().Be("NotFound");
        await _gdprService.DidNotReceiveWithAnyArgs()
            .EraseForUserAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task PurgeAsync_InProduction_RefusesWithoutErasing()
    {
        var userId = Guid.NewGuid();
        _environment.EnvironmentName.Returns(Environments.Production);
        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(MakeUser(userId));

        var result = await _service.PurgeAsync(userId, Guid.NewGuid(), Xunit.TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorKey.Should().Be(AccountDeletionService.PurgeRefusedInProduction);
        await _gdprService.DidNotReceiveWithAnyArgs()
            .EraseForUserAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task PurgeAsync_ActorIsTarget_RefusesWithoutErasing()
    {
        var userId = Guid.NewGuid();
        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(MakeUser(userId));

        var result = await _service.PurgeAsync(userId, userId, Xunit.TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.ErrorKey.Should().Be(AccountDeletionService.PurgeRefusedSelf);
        await _gdprService.DidNotReceiveWithAnyArgs()
            .EraseForUserAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task PurgeAsync_ErasesTheAccountsThatWereMergedIntoThisOne()
    {
        var userId = Guid.NewGuid();
        var mergedIn = Guid.NewGuid();
        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>())
            .Returns(MakeUser(userId) with { MergedUserIds = [mergedIn] });

        await _service.PurgeAsync(userId, ct: Xunit.TestContext.Current.CancellationToken);

        // Sections that do not implement IUserMerge leave their rows on the archived id;
        // erasing only the survivor would never reach them, so each id in the chain is
        // handed to Gdpr's erasure fan-out.
        await _gdprService.Received(1).EraseForUserAsync(mergedIn, Arg.Any<CancellationToken>());
        await _gdprService.Received(1).EraseForUserAsync(userId, Arg.Any<CancellationToken>());
        // The archived id's cache entry too, or its tombstone name stays searchable.
        await _userInfoRefresher.Received(1).RefreshAsync(
            mergedIn, Arg.Any<CancellationToken>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [HumansFact]
    public async Task PurgeAsync_FollowsTheWholeMergeChain()
    {
        var survivor = Guid.NewGuid();
        var middle = Guid.NewGuid();
        var oldest = Guid.NewGuid();
        // oldest -> middle -> survivor: Users reports the whole chain transitively, so the
        // survivor's record lists both archived ids.
        _userService.GetRawUserInfoAsync(survivor, Arg.Any<CancellationToken>())
            .Returns(MakeUser(survivor) with { MergedUserIds = [oldest, middle] });

        await _service.PurgeAsync(survivor, ct: Xunit.TestContext.Current.CancellationToken);

        // Every id in the chain — the archived ids and the survivor — reaches Gdpr, and the
        // survivor goes last so a contributor that throws partway leaves the rest erased.
        await _gdprService.Received(1).EraseForUserAsync(oldest, Arg.Any<CancellationToken>());
        await _gdprService.Received(1).EraseForUserAsync(middle, Arg.Any<CancellationToken>());
        await _gdprService.Received(1).EraseForUserAsync(survivor, Arg.Any<CancellationToken>());
        Received.InOrder(() =>
        {
            _ = _gdprService.EraseForUserAsync(oldest, Arg.Any<CancellationToken>());
            _ = _gdprService.EraseForUserAsync(middle, Arg.Any<CancellationToken>());
            _ = _gdprService.EraseForUserAsync(survivor, Arg.Any<CancellationToken>());
        });
    }

    [HumansFact]
    public async Task PurgeAsync_TombstoneId_SparesSurvivor()
    {
        // The raw read is the whole point: purging an archived id directly must erase that
        // one row. Through the redirecting read it would resolve to the living survivor and
        // erase the whole human instead.
        var archived = Guid.NewGuid();
        var survivor = Guid.NewGuid();
        _userService.GetRawUserInfoAsync(archived, Arg.Any<CancellationToken>())
            .Returns(MakeUser(archived));

        await _service.PurgeAsync(archived, ct: Xunit.TestContext.Current.CancellationToken);

        await _gdprService.Received(1).EraseForUserAsync(archived, Arg.Any<CancellationToken>());
        await _gdprService.DidNotReceive().EraseForUserAsync(survivor, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task PurgeAsync_Success_ErasesEverySection()
    {
        var userId = Guid.NewGuid();
        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(MakeUser(userId));

        var result = await _service.PurgeAsync(userId, ct: Xunit.TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue();
        // An admin purge must not erase less than the scheduled job does.
        await _gdprService.Received(1).EraseForUserAsync(userId, Arg.Any<CancellationToken>());
        // Parity with AnonymizeExpiredAccountAsync: per-user caches that key
        // off identity must also drop on admin purge. The UserInfo entry first —
        // contributors run against the inner UserService.
        await _userInfoRefresher.Received(1).RefreshAsync(
            userId, Arg.Any<CancellationToken>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [HumansFact]
    public async Task PurgeAsync_Success_AuditsWithoutPurgedName()
    {
        var userId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(MakeUser(userId));

        await _service.PurgeAsync(userId, actorId, Xunit.TestContext.Current.CancellationToken);

        // GDPR right-of-access depends on this audit row surviving the purge — which is
        // exactly why it must not quote the identity the purge just collapsed. The user
        // id is the subject; the name would outlive the erasure in a retained table.
        await _auditLogService.Received(1).LogAsync(
            UsersAuditActions.AccountPurged, nameof(User), userId,
            Arg.Is<string>(s => !s.Contains("Test Human")),
            actorId,
            Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task AnonymizeExpiredAccountAsync_UnknownUser_ReturnsNull()
    {
        var userId = Guid.NewGuid();
        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns((UserInfo?)null);

        var result = await _service.AnonymizeExpiredAccountAsync(userId, Xunit.TestContext.Current.CancellationToken);

        result.Should().BeNull();
        await _teamService.DidNotReceiveWithAnyArgs().RevokeAllMembershipsAsync(Guid.Empty, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task AnonymizeExpiredAccountAsync_Valid_ErasesEverySection()
    {
        var userId = Guid.NewGuid();
        var user = MakeUser(userId, email: "expired@example.com", displayName: "Expired Human",
            preferredLanguage: "es");

        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(user);

        var result = await _service.AnonymizeExpiredAccountAsync(userId, Xunit.TestContext.Current.CancellationToken);

        result.Should().NotBeNull();
        result.OriginalEmail.Should().Be("expired@example.com");
        result.OriginalBurnerName.Should().Be("Expired Human");
        result.PreferredLanguage.Should().Be("es");

        await _gdprService.Received(1).EraseForUserAsync(userId, Arg.Any<CancellationToken>());

        await _userInfoRefresher.Received(1).RefreshAsync(
            userId, Arg.Any<CancellationToken>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [HumansFact]
    public async Task AnonymizeExpiredAccountAsync_ErasureFailureRefreshesBeforePropagating()
    {
        // Erasure failures still abort for retry, but earlier committed profile changes must be reloaded.
        var userId = Guid.NewGuid();
        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(MakeUser(userId));
        _gdprService.When(x => x.EraseForUserAsync(userId, Arg.Any<CancellationToken>()))
            .Do(_ => throw new InvalidOperationException("boom"));

        var act = () => _service.AnonymizeExpiredAccountAsync(userId, Xunit.TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<InvalidOperationException>();
        await _userInfoRefresher.Received(1).RefreshAsync(
            userId, CancellationToken.None, Arg.Any<string>(), Arg.Any<string>());
    }

    [HumansFact]
    public async Task PurgeAsync_PartialFanoutFailure_StillInvalidatesTheIdsAlreadyErased()
    {
        // Erasure is interleaved with the cascade, not appended after it: an
        // archived source fully erased before a later id throws still keeps
        // its cache dropped — an admin purge has no daily retry to fix it otherwise.
        var survivor = Guid.NewGuid();
        var archived = Guid.NewGuid();
        _userService.GetRawUserInfoAsync(survivor, Arg.Any<CancellationToken>())
            .Returns(MakeUser(survivor) with { MergedUserIds = [archived] });
        // Chain is [archived, survivor]; the survivor's erasure throws after archived's succeeds.
        _gdprService.When(x => x.EraseForUserAsync(survivor, Arg.Any<CancellationToken>()))
            .Do(_ => throw new InvalidOperationException("boom"));

        var act = () => _service.PurgeAsync(survivor, ct: Xunit.TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<InvalidOperationException>();
        await _gdprService.Received(1).EraseForUserAsync(archived, Arg.Any<CancellationToken>());
        await _userInfoRefresher.Received(1).RefreshAsync(
            archived, Arg.Any<CancellationToken>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [HumansFact]
    public async Task ErasureAndRefreshFailure_PreservesTheErasureError()
    {
        var userId = Guid.NewGuid();
        _userService.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(MakeUser(userId));
        var failure = new IOException("Erasure failed");
        _gdprService.EraseForUserAsync(userId, Arg.Any<CancellationToken>()).Returns(Task.FromException(failure));
        _userInfoRefresher.RefreshAsync(userId, Arg.Any<CancellationToken>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(Task.FromException(new IOException("Refresh failed")));

        var erase = () => _service.AnonymizeExpiredAccountAsync(userId, Xunit.TestContext.Current.CancellationToken);

        (await erase.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(failure);
    }

    private static UserInfo MakeUser(
        Guid userId,
        string? email = "test@example.com",
        string displayName = "Test Human",
        string preferredLanguage = "en",
        bool deletionPending = false)
    {
        var user = new User
        {
            Id = userId,
            Email = email,
            UserName = email,
            BurnerName = displayName,
            DisplayName = displayName,
            PreferredLanguage = preferredLanguage,
        };
        if (deletionPending)
        {
            var now = Instant.FromUtc(2026, 3, 14, 12, 0);
            user.DeletionRequestedAt = now;
            user.DeletionScheduledFor = now.Plus(Duration.FromDays(30));
        }
        return UserInfoFactory.Create(user, [], [], null, [], [], []);
    }

}
