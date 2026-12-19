using Humans.Base.Authorization;
using Humans.Base.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Email.Data;
using Humans.Email.Domain;
using Humans.Email.Services;
using Humans.Base.Configuration;
using Humans.Settings.Contracts;
using Microsoft.Extensions.Options;
using Humans.Base.Enums;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using Humans.Email.Contracts;
using Humans.Users.Contracts;

namespace Humans.Email.Tests.Services;

public sealed class EmailOutboxServiceTests
{
    private readonly Instant _now = Instant.FromUtc(2026, 5, 10, 12, 0);
    private readonly IEmailOutboxRepository _repo = Substitute.For<IEmailOutboxRepository>();
    private readonly ISettingsService _settingsStore = Substitute.For<ISettingsService>();
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly Guid _actorId = Guid.NewGuid();
    private readonly FakeCurrentUserContext _caller = new();
    private readonly EmailOutboxService _service;

    public EmailOutboxServiceTests()
    {
        _caller.AsUser(_actorId);
        _users.GetUserInfoAsync(_actorId, Arg.Any<CancellationToken>()).Returns(UserFixtures.MakeUserInfo(_actorId));
        _service = new EmailOutboxService(
            _repo, _settingsStore, Options.Create(new EmailSettings()), new FakeClock(_now), _audit, _users, _caller);
    }

    [HumansTheory]
    [Xunit.InlineData(false, "2 queued")]
    [Xunit.InlineData(true, "sending paused")]
    public async Task Tiles_Outbox_ShowsRecentSends(bool paused, string state)
    {
        var outbox = Substitute.For<IEmailOutboxManagement>();
        outbox.GetOutboxStatsAsync(0, Arg.Any<CancellationToken>()).Returns(new EmailOutboxStats(100, 2, 9, 1, paused, []));
        using var services = new ServiceCollection().AddSingleton(outbox).BuildServiceProvider();
        var tile = ((ISectionAdminTiles)new Section()).Tiles().Single();

        var value = await tile.Value!(services, CancellationToken.None);

        tile.Policy.Should().Be(PolicyNames.AdminOnly);
        tile.Tools.Single().Policy.Should().Be(PolicyNames.AdminOnly);
        value!.Display.Should().Be("9");
        value.Detail.Should().Be("sent in 24h");
        value.Secondary.Should().Be(state);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task MessageMutation_AuditsOnlyAfterSuccessfulSave(bool discard)
    {
        var id = Guid.NewGuid();
        var committed = false;
        if (discard)
            _repo.DiscardAsync(id, Arg.Any<CancellationToken>()).Returns(_ =>
            {
                committed = true;
                return "recipient@example.org";
            });
        else
            _repo.RetryAsync(id, Arg.Any<CancellationToken>()).Returns(_ =>
            {
                committed = true;
                return "recipient@example.org";
            });
        var action = discard ? EmailAuditActions.EmailOutboxDiscarded : EmailAuditActions.EmailOutboxRetried;
        _audit.LogAsync(action, nameof(EmailOutboxMessage), id, Arg.Any<string>(), _actorId)
            .Returns(_ => { committed.Should().BeTrue(); return Task.CompletedTask; });

        if (discard)
            await _service.DiscardMessageAsync(id);
        else
            await _service.RetryMessageAsync(id);

        await _audit.Received(1).LogAsync(action, nameof(EmailOutboxMessage), id,
            Arg.Is<string>(description => !description.Contains("recipient@example.org", StringComparison.Ordinal)),
            _actorId);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task PauseMutation_AuditsAfterSettingSave(bool paused)
    {
        var committed = false;
        _settingsStore.SetValueAsync(SettingKeys.IsEmailSendingPaused, paused ? "true" : "false",
            Arg.Any<CancellationToken>()).Returns(_ => { committed = true; return Task.CompletedTask; });
        var action = paused ? EmailAuditActions.EmailSendingPaused : EmailAuditActions.EmailSendingResumed;
        _audit.LogAsync(action, "EmailSending", Guid.Empty, Arg.Any<string>(), _actorId)
            .Returns(_ => { committed.Should().BeTrue(); return Task.CompletedTask; });

        await _service.SetEmailPausedAsync(paused);

        await _audit.Received(1).LogAsync(action, "EmailSending", Guid.Empty,
            Arg.Any<string>(), _actorId);
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task MessageMutation_MissingOrFailedSave_DoesNotAudit(bool discard)
    {
        var id = Guid.NewGuid();
        _repo.RetryAsync(id, Arg.Any<CancellationToken>()).Returns((string?)null);
        _repo.DiscardAsync(id, Arg.Any<CancellationToken>()).Returns((string?)null);
        if (discard)
            (await _service.DiscardMessageAsync(id)).Should().BeNull();
        else
            (await _service.RetryMessageAsync(id)).Should().BeNull();
        _audit.ReceivedCalls().Should().BeEmpty();

        if (discard)
            _repo.DiscardAsync(id, Arg.Any<CancellationToken>())
                .Returns(Task.FromException<string?>(new InvalidOperationException("save failed")));
        else
            _repo.RetryAsync(id, Arg.Any<CancellationToken>())
                .Returns(Task.FromException<string?>(new InvalidOperationException("save failed")));
        Func<Task> mutate = () => discard
            ? _service.DiscardMessageAsync(id)
            : _service.RetryMessageAsync(id);
        await mutate.Should().ThrowAsync<InvalidOperationException>().WithMessage("save failed");
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetOutboxStatsAsync_ReturnsNewestRecentMessages()
    {
        var middle = BuildMessage(_now - Duration.FromHours(1));
        var newer = BuildMessage(_now);

        _repo.GetRecentAsync(2, Arg.Any<CancellationToken>())
            .Returns([newer, middle]);

        var result = await _service.GetOutboxStatsAsync(recentMessageCount: 2);

        result.RecentMessages.Select(m => m.Id).Should().Equal(newer.Id, middle.Id);
    }

    [HumansFact]
    public async Task GetMessagesForUserAsync_ReturnsNewestFirst()
    {
        var userId = Guid.NewGuid();
        var older = BuildMessage(_now - Duration.FromHours(2), userId);
        var newer = BuildMessage(_now - Duration.FromHours(1), userId);

        _repo.GetForUserAsync(userId, Arg.Any<CancellationToken>())
            .Returns([newer, older]);

        var result = await _service.GetMessagesForUserAsync(userId);

        result.Select(m => m.Id).Should().Equal(newer.Id, older.Id);
    }

    [HumansFact]
    public async Task HistoryAndExport_UnconfirmedAddress_HideBody()
    {
        // The confirmation mail goes to an address the account has yet to prove it reads. Its link must not
        // be readable from the account's own history or export, or nobody would need the mailbox.
        var userId = Guid.NewGuid();
        var own = BuildMessage(_now, userId);
        var unconfirmed = BuildMessage(_now, userId);
        unconfirmed.RecipientEmail = "someone-else@example.org";
        unconfirmed.HtmlBody = "<a href=\"https://x/Users/Emails/Confirm?token=secret\">Confirm</a>";
        _repo.GetForUserAsync(userId, Arg.Any<CancellationToken>()).Returns([own, unconfirmed]);
        _users.GetUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(UserInfo.Create(
            new User { Id = userId },
            [
                new UserEmail { Id = Guid.NewGuid(), UserId = userId, Email = "Human@Example.org", IsVerified = true },
                new UserEmail { Id = Guid.NewGuid(), UserId = userId, Email = "someone-else@example.org" },
            ],
            [], profile: null));

        var history = await _service.GetMessagesForUserAsync(userId);
        var export = System.Text.Json.JsonSerializer.Serialize(
            (await _service.ContributeForUserAsync(userId, CancellationToken.None)).Single().Data);

        history.Select(m => m.HtmlBody).Should().Equal("<p>Body</p>", null);
        export.Should().Contain("someone-else@example.org").And.NotContain("secret");
    }

    [HumansFact]
    public async Task IsEmailPausedAsync_ReturnsTrueWhenSettingIsTrue()
    {
        _settingsStore.GetValueAsync(
                SettingKeys.IsEmailSendingPaused,
                Arg.Any<CancellationToken>())
            .Returns("true");

        var result = await _service.IsEmailPausedAsync();

        result.Should().BeTrue();
    }

    [HumansFact]
    public async Task OutboxMutations_SystemCaller_RefuseBeforeWriting()
    {
        _caller.AsSystem("job");

        await FluentActions.Awaiting(() => _service.RetryMessageAsync(Guid.NewGuid())).Should().ThrowAsync<AccessDeniedException>();
        await FluentActions.Awaiting(() => _service.SetEmailPausedAsync(true)).Should().ThrowAsync<AccessDeniedException>();
        _repo.ReceivedCalls().Should().BeEmpty();
        _settingsStore.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task SetEmailPausedAsync_WritesSetting()
    {
        await _service.SetEmailPausedAsync(true);

        await _settingsStore.Received(1).SetValueAsync(
            SettingKeys.IsEmailSendingPaused,
            "true",
            Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ContributeForUserAsync_EmitsTheOutboxSliceForTheHuman()
    {
        var userId = Guid.NewGuid();
        _repo.GetForUserAsync(userId, Arg.Any<CancellationToken>())
            .Returns([BuildMessage(_now, userId)]);

        var slices = await _service.ContributeForUserAsync(userId, CancellationToken.None);

        var slice = slices.Should().ContainSingle().Subject;
        slice.SectionName.Should().Be(EmailOutboxService.EmailOutbox);
        System.Text.Json.JsonSerializer.Serialize(slice.Data)
            .Should().Contain("human@example.org");
    }

    [HumansFact]
    public async Task ContributeForIdentityChainAsync_ExportsRowsLeftOnArchivedAccounts()
    {
        var survivor = Guid.NewGuid();
        var archivedA = Guid.NewGuid();
        var archivedB = Guid.NewGuid();
        var older = BuildMessage(_now - Duration.FromDays(2), archivedA);
        older.RecipientEmail = "older@example.org";
        var newer = BuildMessage(_now - Duration.FromDays(1), archivedB);
        newer.RecipientEmail = "newer@example.org";
        _repo.GetForUserAsync(archivedA, Arg.Any<CancellationToken>()).Returns([older]);
        _repo.GetForUserAsync(archivedB, Arg.Any<CancellationToken>()).Returns([newer]);

        var slices = await _service.ContributeForIdentityChainAsync(
            survivor, [survivor, archivedA, archivedB], CancellationToken.None);

        var slice = slices.Should().ContainSingle().Subject;
        slice.SectionName.Should().Be(EmailOutboxService.EmailOutboxMergedAccounts);
        var json = System.Text.Json.JsonSerializer.Serialize(slice.Data);
        json.IndexOf("newer@example.org", StringComparison.Ordinal)
            .Should().BeLessThan(json.IndexOf("older@example.org", StringComparison.Ordinal), "newest first");
        // The survivor's own rows already come from ContributeForUserAsync.
        await _repo.DidNotReceive().GetForUserAsync(survivor, Arg.Any<CancellationToken>());
        _service.ErasureDeclaration.Should().ContainKey(EmailOutboxService.EmailOutboxMergedAccounts);
    }

    [HumansFact]
    public async Task ContributeForIdentityChainAsync_UnmergedAccount_ContributesNothing()
    {
        var survivor = Guid.NewGuid();

        var slices = await _service.ContributeForIdentityChainAsync(
            survivor, [survivor], CancellationToken.None);

        slices.Should().BeEmpty();
        await _repo.DidNotReceive().GetForUserAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task ReassignAsync_DelegatesMergeToOutboxRepository()
    {
        var sourceUserId = Guid.NewGuid();
        var targetUserId = Guid.NewGuid();

        await _service.ReassignAsync(sourceUserId, targetUserId, _actorId, _now, CancellationToken.None);

        await _repo.Received(1).ReassignToUserAsync(sourceUserId, targetUserId);
    }

    [HumansFact]
    public async Task EraseForUserAsync_DropsEveryRowForTheHuman()
    {
        // Not just the Sent ones the retention sweep reaches — failed and queued
        // rows carry the same address, name and rendered body.
        var userId = Guid.NewGuid();

        await _service.EraseForUserAsync(userId, CancellationToken.None);

        await _repo.Received(1).DeleteForUserAsync(userId, Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task GetDailySendCountsAsync_AggregatesAcrossTemplatesPerDay()
    {
        var day = new LocalDate(2026, 8, 15);
        _repo.GetDailySendCountsSinceAsync(Arg.Any<LocalDate>(), Arg.Any<CancellationToken>())
            .Returns([
                new EmailDailySendCount { Date = day, TemplateName = "welcome", SentCount = 3, FailedCount = 1 },
                new EmailDailySendCount { Date = day, TemplateName = "reminder", SentCount = 2, FailedCount = 0 },
            ]);

        var result = await _service.GetDailySendCountsAsync();

        var byDay = result.ByDay.Should().ContainSingle().Subject;
        byDay.Date.Should().Be(day);
        byDay.SentCount.Should().Be(5);
        byDay.FailedCount.Should().Be(1);
    }

    [HumansFact]
    public async Task GetDailySendCountsAsync_RanksTopTemplatesByVolume()
    {
        var day = new LocalDate(2026, 8, 15);
        _repo.GetDailySendCountsSinceAsync(Arg.Any<LocalDate>(), Arg.Any<CancellationToken>())
            .Returns([
                new EmailDailySendCount { Date = day, TemplateName = "small", SentCount = 1, FailedCount = 0 },
                new EmailDailySendCount { Date = day, TemplateName = "big", SentCount = 100, FailedCount = 0 },
            ]);

        var result = await _service.GetDailySendCountsAsync();

        result.TopTemplates.First().TemplateName.Should().Be("big");
    }

    [HumansFact]
    public async Task PreviewDailySendCountBackfillAsync_ExcludesExistingKeys()
    {
        var day = new LocalDate(2026, 8, 15);
        _repo.GetSentSinceAsync(Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns([BuildOutboxMessage(day.AtMidnight().InUtc().ToInstant(), EmailOutboxStatus.Sent, "welcome")]);
        _repo.GetDailySendCountKeysAsync(Arg.Any<CancellationToken>())
            .Returns(new HashSet<(LocalDate, string)> { (day, "welcome") });

        var preview = await _service.PreviewDailySendCountBackfillAsync();

        preview.RowsToAdd.Should().Be(0);
    }

    [HumansFact]
    public async Task PreviewDailySendCountBackfillAsync_IncludesMissingKeys()
    {
        var day = new LocalDate(2026, 8, 15);
        _repo.GetSentSinceAsync(Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns([BuildOutboxMessage(day.AtMidnight().InUtc().ToInstant(), EmailOutboxStatus.Sent, "welcome")]);
        _repo.GetDailySendCountKeysAsync(Arg.Any<CancellationToken>())
            .Returns(new HashSet<(LocalDate, string)>());

        var preview = await _service.PreviewDailySendCountBackfillAsync();

        preview.RowsToAdd.Should().Be(1);
        preview.Sample.Should().ContainSingle(r => r.Date == day && r.TemplateName == "welcome" && r.SentCount == 1);
    }

    [HumansFact]
    public async Task PreviewDailySendCountBackfillAsync_ExcludesTestAddresses()
    {
        var day = new LocalDate(2026, 8, 15);
        var testMessages = new[]
        {
            BuildOutboxMessage(day.AtMidnight().InUtc().ToInstant(), EmailOutboxStatus.Sent, "welcome"),
            BuildOutboxMessage(day.AtMidnight().InUtc().ToInstant(), EmailOutboxStatus.Sent, "welcome"),
        };
        testMessages[0].RecipientEmail = "bot@localhost";
        testMessages[1].RecipientEmail = "bot@ticketstub.local";
        _repo.GetSentSinceAsync(Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns(testMessages);
        _repo.GetDailySendCountKeysAsync(Arg.Any<CancellationToken>())
            .Returns(new HashSet<(LocalDate, string)>());

        var preview = await _service.PreviewDailySendCountBackfillAsync();

        preview.RowsToAdd.Should().Be(0);
    }

    [HumansFact]
    public async Task PreviewDailySendCountBackfillAsync_SentRows_UseSentDate()
    {
        // Sent on 8/16 despite being created on 8/15 — the sent-day is authoritative for Sent rows.
        var createdAt = new LocalDate(2026, 8, 15).AtMidnight().InUtc().ToInstant();
        var sentAt = new LocalDate(2026, 8, 16).AtMidnight().InUtc().ToInstant();
        var sent = BuildOutboxMessage(createdAt, EmailOutboxStatus.Sent, "welcome");
        sent.SentAt = sentAt;

        _repo.GetSentSinceAsync(Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns([sent]);
        _repo.GetDailySendCountKeysAsync(Arg.Any<CancellationToken>())
            .Returns(new HashSet<(LocalDate, string)>());

        var preview = await _service.PreviewDailySendCountBackfillAsync();

        preview.Sample.Should().ContainSingle(r => r.Date == new LocalDate(2026, 8, 16) && r.TemplateName == "welcome");
    }

    [HumansFact]
    public async Task PreviewDailySendCountBackfillAsync_NeverBackfillsFailedCount()
    {
        // A failed message's actual failure day isn't recoverable
        // from the outbox's final-state-only rows, so a backfilled row carries only
        // the deliveries — FailedCount stays 0 and the failure day is left for the
        // live processor. The row below is the tempting case: RetryCount says it
        // failed twice before it went out, and those two failures still do not
        // become a FailedCount, because the days they happened on are gone.
        // Rows that only ever failed never reach here at all — the repository's
        // GetSentSinceAsync excludes them, pinned by
        // EmailOutboxRepositoryTests.GetSentSinceAsync_ExcludesFailedQueuedAndBeforeCutoff.
        var day = new LocalDate(2026, 8, 15);
        var retried = BuildOutboxMessage(day.AtMidnight().InUtc().ToInstant(), EmailOutboxStatus.Sent, "reminder");
        retried.RetryCount = 2;
        _repo.GetSentSinceAsync(Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns([retried]);
        _repo.GetDailySendCountKeysAsync(Arg.Any<CancellationToken>())
            .Returns(new HashSet<(LocalDate, string)>());

        var preview = await _service.PreviewDailySendCountBackfillAsync();

        preview.Sample.Should().ContainSingle(r => r.TemplateName == "reminder" && r.FailedCount == 0);
    }

    [HumansFact]
    public async Task PreviewDailySendCountBackfillAsync_ExcludesToday()
    {
        // The live processor may already be counting today — never merge a
        // historical group into a day it's still writing to.
        var today = _now.InUtc().Date;
        _repo.GetSentSinceAsync(Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns([BuildOutboxMessage(today.AtMidnight().InUtc().ToInstant(), EmailOutboxStatus.Sent, "welcome")]);
        _repo.GetDailySendCountKeysAsync(Arg.Any<CancellationToken>())
            .Returns(new HashSet<(LocalDate, string)>());

        var preview = await _service.PreviewDailySendCountBackfillAsync();

        preview.RowsToAdd.Should().Be(0);
    }

    [HumansFact]
    public async Task BackfillDailySendCountsAsync_ExistingKeys_AreNotOverwritten()
    {
        var day = new LocalDate(2026, 8, 15);
        _repo.GetSentSinceAsync(Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns([BuildOutboxMessage(day.AtMidnight().InUtc().ToInstant(), EmailOutboxStatus.Sent, "welcome")]);
        // Simulate the row already existing (written earlier by the processor or a prior backfill run).
        _repo.GetDailySendCountKeysAsync(Arg.Any<CancellationToken>())
            .Returns(new HashSet<(LocalDate, string)> { (day, "welcome") });

        var added = await _service.BackfillDailySendCountsAsync();

        added.Should().Be(0);
        await _repo.DidNotReceive().AddDailySendCountsAsync(
            Arg.Any<IReadOnlyList<EmailDailySendCount>>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task BackfillDailySendCountsAsync_AddsOnlyMissingRows()
    {
        var day = new LocalDate(2026, 8, 15);
        _repo.GetSentSinceAsync(Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns([BuildOutboxMessage(day.AtMidnight().InUtc().ToInstant(), EmailOutboxStatus.Sent, "welcome")]);
        _repo.GetDailySendCountKeysAsync(Arg.Any<CancellationToken>())
            .Returns(new HashSet<(LocalDate, string)>());

        var added = await _service.BackfillDailySendCountsAsync();

        added.Should().Be(1);
        await _repo.Received(1).AddDailySendCountsAsync(
            Arg.Is<IReadOnlyList<EmailDailySendCount>>(rows =>
                rows.Count == 1 && rows[0].Date == day && rows[0].TemplateName == "welcome" && rows[0].SentCount == 1),
            Arg.Any<CancellationToken>());
        await _audit.Received(1).LogAsync(EmailAuditActions.EmailDailySendCountsBackfilled, nameof(EmailDailySendCount),
            Guid.Empty, Arg.Any<string>(), _actorId);
    }

    private static EmailOutboxMessage BuildOutboxMessage(Instant createdAt, EmailOutboxStatus status, string templateName) => new()
    {
        Id = Guid.NewGuid(),
        RecipientEmail = "human@example.org",
        Subject = "Subject",
        HtmlBody = "<p>Body</p>",
        TemplateName = templateName,
        Status = status,
        CreatedAt = createdAt,
        SentAt = status == EmailOutboxStatus.Sent ? createdAt : null,
    };

    private static EmailOutboxMessage BuildMessage(Instant createdAt, Guid? userId = null) => new()
    {
        Id = Guid.NewGuid(),
        RecipientEmail = "human@example.org",
        Subject = "Subject",
        HtmlBody = "<p>Body</p>",
        Status = EmailOutboxStatus.Queued,
        CreatedAt = createdAt,
        UserId = userId,
    };
}
