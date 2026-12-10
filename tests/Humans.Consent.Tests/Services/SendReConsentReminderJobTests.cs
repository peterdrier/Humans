using Microsoft.Extensions.Logging;
using Humans.Consent.Services;
using Microsoft.Extensions.Localization;
using Humans.Base.Extensions;
using AwesomeAssertions;
using Humans.Base.Configuration;
using Humans.Consent.Contracts;
using Humans.Consent.Data;
using Humans.Consent.Domain;
using Humans.Consent.Jobs;
using Humans.Consent.Tests.Infrastructure;
using Humans.Email.Contracts;
using Humans.Users.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using Xunit;

namespace Humans.Consent.Tests.Services;

public sealed class SendReConsentReminderJobTests
{
    public enum CooldownHistory { Never, Recent, Expired }

    [HumansTheory]
    [InlineData(UserState.Deleted)]
    [InlineData(UserState.Merged)]
    public async Task ExecuteAsync_TombstoneRecipient_LeavesCooldownUnstamped(UserState state)
    {
        var now = Instant.FromUtc(2026, 10, 2, 4, 0);
        var unavailable = MakeUser("archived@example.org") with { State = state };
        var available = MakeUser("human@example.org");
        var consent = Substitute.For<IConsentService>();
        consent.GetUsersPastConsentDeadlineAsync(Arg.Any<Duration?>()).Returns([unavailable.Id, available.Id]);
        consent.GetPendingDocumentNamesAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(["Pending document"]);
        var users = Substitute.For<IUserService>();
        users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>())
            .Returns(new Dictionary<Guid, UserInfo> { [unavailable.Id] = unavailable, [available.Id] = available });
        var repo = Substitute.For<IConsentReminderRepository>();
        repo.GetByUserIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>()).Returns([]);
        var email = Substitute.For<IEmailService>();
        var job = new SendReConsentReminderJob(consent, users, new ConsentReminderService(repo, users), email,
            TestConsentEmails.Create(), Options.Create(new EmailSettings { ConsentReminderCooldownDays = 7 }),
            NullLogger<SendReConsentReminderJob>.Instance, new FakeClock(now));

        await job.ExecuteAsync();

        var message = (EmailMessage)email.ReceivedCalls().Should().ContainSingle().Subject.GetArguments()[0]!;
        message.UserId.Should().Be(available.Id);
        await repo.DidNotReceive().UpsertAsync(unavailable.Id, Arg.Any<Instant>(), Arg.Any<CancellationToken>());
        await repo.Received(1).UpsertAsync(available.Id, now, CancellationToken.None);
    }

    [HumansTheory]
    [InlineData(CooldownHistory.Never)]
    [InlineData(CooldownHistory.Recent)]
    [InlineData(CooldownHistory.Expired)]
    public async Task ExecuteAsync_MergedAliases_UsesOneCooldownCycle(CooldownHistory history)
    {
        var now = Instant.FromUtc(2026, 10, 2, 4, 0);
        var archivedId = Guid.NewGuid();
        var person = MakeUser("human@example.org") with { MergedUserIds = [archivedId] };
        var consent = Substitute.For<IConsentService>();
        consent.GetUsersPastConsentDeadlineAsync(Arg.Any<Duration?>()).Returns([archivedId, person.Id]);
        consent.GetPendingDocumentNamesAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(["Pending document"]);
        var users = Substitute.For<IUserService>();
        users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>())
            .Returns(new Dictionary<Guid, UserInfo> { [archivedId] = person, [person.Id] = person });
        var repo = Substitute.For<IConsentReminderRepository>();
        repo.GetByUserIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>()).Returns(history == CooldownHistory.Never
            ? [] : [new ConsentReminder { UserId = archivedId, LastSentAt = now - Duration.FromDays(history == CooldownHistory.Recent ? 1 : 8) }]);
        var email = Substitute.For<IEmailService>();
        var job = new SendReConsentReminderJob(consent, users, new ConsentReminderService(repo, users), email,
            TestConsentEmails.Create(), Options.Create(new EmailSettings { ConsentReminderCooldownDays = 7 }),
            NullLogger<SendReConsentReminderJob>.Instance, new FakeClock(now));

        await job.ExecuteAsync();

        if (history == CooldownHistory.Recent)
        {
            email.ReceivedCalls().Should().BeEmpty();
            await repo.DidNotReceiveWithAnyArgs().UpsertAsync(default, default, default);
        }
        else
        {
            var message = (EmailMessage)email.ReceivedCalls().Should().ContainSingle().Subject.GetArguments()[0]!;
            message.UserId.Should().Be(person.Id);
            message.DeliveryId.Should().NotBeNull();
            await repo.Received(1).UpsertAsync(person.Id, now, CancellationToken.None);
            await repo.DidNotReceive().UpsertAsync(archivedId, Arg.Any<Instant>(), Arg.Any<CancellationToken>());
        }
    }

    [HumansTheory]
    [InlineData(ReminderBoundary.Read)]
    [InlineData(ReminderBoundary.Email)]
    [InlineData(ReminderBoundary.Stamp)]
    [InlineData(ReminderBoundary.PriorFailure)]
    [InlineData(ReminderBoundary.UnitCancellation)]
    public async Task Job_Shutdown_FinishesStartedUnit(ReminderBoundary boundary)
    {
        using var shutdown = new CancellationTokenSource();
        var now = Instant.FromUtc(2026, 10, 2, 4, 0);
        var first = MakeUser("first@example.com");
        var next = MakeUser("next@example.com");
        var membership = Substitute.For<IConsentService>();
        membership.GetUsersPastConsentDeadlineAsync(Arg.Any<Duration?>(), Arg.Any<CancellationToken>()).Returns(new[] { first.Id, next.Id });
        membership.GetPendingDocumentNamesAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(["Pending document"]);
        var users = Substitute.For<IUserService>();
        users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo> { [first.Id] = first, [next.Id] = next });
        var repo = Substitute.For<IConsentReminderRepository>();
        repo.GetByUserIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>()).Returns([]);
        if (boundary == ReminderBoundary.Read)
            repo.GetByUserIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), shutdown.Token)
                .Returns(async Task<IReadOnlyList<ConsentReminder>> (_) =>
                { await shutdown.CancelAsync(); throw new OperationCanceledException(shutdown.Token); });
        Exception failure = boundary is ReminderBoundary.UnitCancellation ? new OperationCanceledException("Enqueue dependency stopped")
            : new IOException("Enqueue failed");
        var email = Substitute.For<IEmailService>();
        email.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            if (boundary is ReminderBoundary.Email or ReminderBoundary.PriorFailure or ReminderBoundary.UnitCancellation) await shutdown.CancelAsync();
            if (boundary is ReminderBoundary.PriorFailure or ReminderBoundary.UnitCancellation) throw failure;
            call.Arg<CancellationToken>().ThrowIfCancellationRequested();
        });
        repo.UpsertAsync(Arg.Any<Guid>(), now, Arg.Any<CancellationToken>()).Returns(async call =>
        {
            if (boundary is ReminderBoundary.Stamp) await shutdown.CancelAsync();
            call.Arg<CancellationToken>().ThrowIfCancellationRequested();
        });
        var logger = new CapturingLogger<SendReConsentReminderJob>();
        var job = new SendReConsentReminderJob(membership, users, new ConsentReminderService(repo, users), email,
            TestConsentEmails.Create(), Options.Create(new EmailSettings { ConsentReminderCooldownDays = 7 }),
            logger, new FakeClock(now));

        var error = await Record.ExceptionAsync(() => job.ExecuteAsync(shutdown.Token));

        await email.DidNotReceive().SendAsync(Arg.Is<EmailMessage>(m => m.UserId == next.Id), Arg.Any<CancellationToken>());
        if (boundary is ReminderBoundary.UnitCancellation)
        {
            error.Should().BeSameAs(failure);
            logger.Entries.Should().Contain(entry => entry.Level == LogLevel.Error && entry.Exception == failure);
        }
        else if (boundary is ReminderBoundary.PriorFailure)
        {
            error.Should().BeOfType<AggregateException>().Which.InnerExceptions.Should().ContainSingle().Which.Should().BeSameAs(failure);
        }
        else
        {
            error.Should().BeAssignableTo<OperationCanceledException>();
            logger.Entries.Should().NotContain(entry => entry.Level == LogLevel.Error);
            if (boundary is ReminderBoundary.Read) await email.DidNotReceiveWithAnyArgs().SendAsync(default!);
            else
            {
                await email.Received(1).SendAsync(Arg.Is<EmailMessage>(m => m.UserId == first.Id && m.DeliveryId != null), CancellationToken.None);
                await repo.Received(1).UpsertAsync(first.Id, now, CancellationToken.None);
            }
        }
    }

    [HumansTheory]
    [InlineData("send", "en", "en")]
    [InlineData("stamp", "en", "en")]
    [InlineData("success", "en", "en")]
    [InlineData("success", "es", "es")]
    [InlineData("success", "", "en")]
    [InlineData("success", " ", "en")]
    [InlineData("success", "not a culture!", "en")]
    [InlineData("success", "fr-FR", "en")]
    public async Task Job_OneRecipientFails_SendsLaterReminders(string outcome, string language, string expectedLanguage)
    {
        using var serverCulture = new CultureScope("fr");
        var now = Instant.FromUtc(2026, 10, 2, 4, 0);
        var first = MakeUser("first@example.com") with { PreferredLanguage = language };
        var next = MakeUser("next@example.com");
        var cooling = MakeUser("cooling@example.com");
        var membership = Substitute.For<IConsentService>();
        membership.GetUsersPastConsentDeadlineAsync(Arg.Any<Duration?>(), Arg.Any<CancellationToken>())
            .Returns(new[] { first.Id, next.Id, cooling.Id });
        membership.GetPendingDocumentNamesAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(["Pending document"]);
        var users = Substitute.For<IUserService>();
        users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo>
            {
                [first.Id] = first,
                [next.Id] = next,
                [cooling.Id] = cooling
            });
        var reminderRepo = Substitute.For<IConsentReminderRepository>();
        reminderRepo.GetByUserIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns([new ConsentReminder { UserId = cooling.Id, LastSentAt = now }]);
        var email = Substitute.For<IEmailService>();
        var failure = new IOException("Recipient failure");
        if (string.Equals(outcome, "send", StringComparison.Ordinal))
            email.SendAsync(Arg.Is<EmailMessage>(m => m.RecipientEmail == first.Email), Arg.Any<CancellationToken>())
                .Returns(Task.FromException(failure));
        if (string.Equals(outcome, "stamp", StringComparison.Ordinal))
            reminderRepo.UpsertAsync(first.Id, now, Arg.Any<CancellationToken>())
                .Returns(Task.FromException(failure));
        var emailMessages = new ConsentEmails(
            Options.Create(new EmailSettings { BaseUrl = TestConsentEmails.BaseUrl }),
            new StringLocalizer<ConsentResource>(new ResourceManagerStringLocalizerFactory(
                Options.Create(new LocalizationOptions()), NullLoggerFactory.Instance)),
            NullLogger<ConsentEmails>.Instance);
        var job = new SendReConsentReminderJob(membership, users, new ConsentReminderService(reminderRepo, users), email,
            emailMessages, Options.Create(new EmailSettings { ConsentReminderCooldownDays = 7, ConsentReminderDaysBeforeSuspension = 3 }),
            NullLogger<SendReConsentReminderJob>.Instance, new FakeClock(now));

        var error = await Record.ExceptionAsync(() => job.ExecuteAsync());
        var expectedCulture = System.Globalization.CultureInfo.GetCultureInfo(expectedLanguage);
        var expectedSubject = string.Format(expectedCulture, new System.Resources.ResourceManager(typeof(ConsentResource))
            .GetString("Consent_Email_ReConsentReminder_Subject", expectedCulture)!, 3);

        await email.Received(1).SendAsync(
            Arg.Is<EmailMessage>(m => m.RecipientEmail == first.Email
                && m.Subject == expectedSubject), Arg.Any<CancellationToken>());
        await email.Received(1).SendAsync(
            Arg.Is<EmailMessage>(m => m.RecipientEmail == next.Email), Arg.Any<CancellationToken>());
        await membership.Received(1).GetUsersPastConsentDeadlineAsync(
            Duration.FromDays(3));
        await reminderRepo.Received(1).UpsertAsync(next.Id, now, Arg.Any<CancellationToken>());
        await email.DidNotReceive().SendAsync(
            Arg.Is<EmailMessage>(m => m.RecipientEmail == cooling.Email), Arg.Any<CancellationToken>());
        if (string.Equals(outcome, "success", StringComparison.Ordinal))
        {
            error.Should().BeNull();
        }
        else
        {
            error.Should().BeOfType<AggregateException>().Subject.InnerExceptions
                .Should().ContainSingle().Which.Should().BeSameAs(failure);
        }
        if (string.Equals(outcome, "send", StringComparison.Ordinal))
            await reminderRepo.DidNotReceive().UpsertAsync(first.Id, Arg.Any<Instant>(), Arg.Any<CancellationToken>());
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Job_StampFailsThenRetry_ReusesDeliveryId(bool previouslyReminded)
    {
        var now = Instant.FromUtc(2026, 10, 2, 4, 0);
        var clock = new FakeClock(now);
        var member = MakeUser("member@example.com");
        var membership = Substitute.For<IConsentService>();
        membership.GetUsersPastConsentDeadlineAsync(Arg.Any<Duration?>(), Arg.Any<CancellationToken>())
            .Returns(new[] { member.Id });
        membership.GetPendingDocumentNamesAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(["Pending document"]);
        var users = Substitute.For<IUserService>();
        users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo> { [member.Id] = member });
        var stamps = new List<ConsentReminder>();
        if (previouslyReminded)
            stamps.Add(new ConsentReminder { UserId = member.Id, LastSentAt = now - Duration.FromDays(14) });
        var repo = Substitute.For<IConsentReminderRepository>();
        repo.GetByUserIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(_ => stamps.ToList());
        var failStamp = true;
        repo.UpsertAsync(member.Id, Arg.Any<Instant>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                if (failStamp)
                {
                    failStamp = false;
                    return Task.FromException(new IOException("Stamp unavailable"));
                }
                stamps.Clear();
                stamps.Add(new ConsentReminder { UserId = member.Id, LastSentAt = call.Arg<Instant>() });
                return Task.CompletedTask;
            });
        var deliveries = new List<EmailMessage>();
        var email = Substitute.For<IEmailService>();
        email.When(sender => sender.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>()))
            .Do(call => deliveries.Add(call.Arg<EmailMessage>()));
        var job = new SendReConsentReminderJob(membership, users, new ConsentReminderService(repo, users), email,
            TestConsentEmails.Create(), Options.Create(new EmailSettings { ConsentReminderCooldownDays = 7 }),
            NullLogger<SendReConsentReminderJob>.Instance, clock);
        var action = () => job.ExecuteAsync(TestContext.Current.CancellationToken);

        await action.Should().ThrowAsync<AggregateException>();
        await action();
        await action();

        deliveries.Should().HaveCount(2);
        deliveries[0].DeliveryId.Should().NotBeNull();
        deliveries[1].DeliveryId.Should().Be(deliveries[0].DeliveryId);

        clock.Advance(Duration.FromDays(8));
        await action();

        deliveries.Should().HaveCount(3);
        deliveries[2].DeliveryId.Should().NotBeNull().And.NotBe(deliveries[0].DeliveryId!.Value);
    }

    [HumansFact]
    public async Task UnrelatedCancellation_StopsFanoutInsteadOfAggregating()
    {
        var now = Instant.FromUtc(2026, 10, 2, 4, 0);
        var first = MakeUser("first@example.com");
        var next = MakeUser("next@example.com");
        var membership = Substitute.For<IConsentService>();
        membership.GetUsersPastConsentDeadlineAsync(Arg.Any<Duration?>(), Arg.Any<CancellationToken>())
            .Returns(new[] { first.Id, next.Id });
        membership.GetPendingDocumentNamesAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(["Pending document"]);
        var users = Substitute.For<IUserService>();
        users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, UserInfo> { [first.Id] = first, [next.Id] = next });
        var reminderRepo = Substitute.For<IConsentReminderRepository>();
        reminderRepo.GetByUserIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns([]);
        var email = Substitute.For<IEmailService>();
        email.SendAsync(Arg.Is<EmailMessage>(m => m.RecipientEmail == first.Email), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new OperationCanceledException()));
        var job = new SendReConsentReminderJob(membership, users, new ConsentReminderService(reminderRepo, users), email,
            TestConsentEmails.Create(), Options.Create(new EmailSettings { ConsentReminderCooldownDays = 7 }),
            NullLogger<SendReConsentReminderJob>.Instance, new FakeClock(now));

        var error = await Record.ExceptionAsync(() => job.ExecuteAsync());

        error.Should().BeOfType<OperationCanceledException>();
        await email.DidNotReceive().SendAsync(
            Arg.Is<EmailMessage>(m => m.RecipientEmail == next.Email), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Execute_UnsignedDocuments_ListsOnlyRecipientsPendingConsents()
    {
        var now = Instant.FromUtc(2026, 10, 2, 4, 0);
        var first = MakeUser("first@example.org");
        var next = MakeUser("next@example.org");
        var completed = MakeUser("completed@example.org");
        var consent = Substitute.For<IConsentService>();
        consent.GetUsersPastConsentDeadlineAsync(Arg.Any<Duration?>()).Returns([first.Id, next.Id, completed.Id]);
        consent.GetPendingDocumentNamesAsync(first.Id).Returns(["Privacy policy"]);
        consent.GetPendingDocumentNamesAsync(next.Id).Returns(["Volunteer agreement"]);
        consent.GetPendingDocumentNamesAsync(completed.Id).Returns([]);
        var users = Substitute.For<IUserService>();
        users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>()).Returns(
            new Dictionary<Guid, UserInfo> { [first.Id] = first, [next.Id] = next, [completed.Id] = completed });
        var repo = Substitute.For<IConsentReminderRepository>();
        repo.GetByUserIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>()).Returns([]);
        var email = Substitute.For<IEmailService>();
        var job = new SendReConsentReminderJob(consent, users, new ConsentReminderService(repo, users), email,
            TestConsentEmails.Create(), Options.Create(new EmailSettings()),
            NullLogger<SendReConsentReminderJob>.Instance, new FakeClock(now));

        await job.ExecuteAsync();

        var messages = email.ReceivedCalls().Select(call => (EmailMessage)call.GetArguments()[0]!).ToList();
        messages.Should().HaveCount(2);
        await repo.DidNotReceive().UpsertAsync(completed.Id, Arg.Any<Instant>(), Arg.Any<CancellationToken>());
        messages.Single(message => message.UserId == first.Id).HtmlBody.Should()
            .Contain("<li>Privacy policy</li>").And.NotContain("Volunteer agreement");
        messages.Single(message => message.UserId == next.Id).HtmlBody.Should()
            .Contain("<li>Volunteer agreement</li>").And.NotContain("Privacy policy");
    }

    private static UserInfo MakeUser(string email)
    {
        var user = new User { Id = Guid.NewGuid(), BurnerName = "Member" };
        return UserInfo.Create(user,
            [new UserEmail { Id = Guid.NewGuid(), UserId = user.Id, Email = email, IsVerified = true, IsPrimary = true }], [], null);
    }
}

public enum ReminderBoundary { Read, Email, Stamp, PriorFailure, UnitCancellation }
