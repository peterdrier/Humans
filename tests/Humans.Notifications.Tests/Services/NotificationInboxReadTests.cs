using NodaTime;
using AwesomeAssertions;
using Humans.Notifications.Contracts;
using Humans.Notifications.Services;
using Humans.Users.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Humans.Notifications.Tests.Services;

/// <summary>
/// The composition <see cref="NotificationInboxRead"/> does for the machine API: the unread
/// tab of the inbox service, newest first, plus the viewer's meters, highest priority first.
/// The inbox service and the meter contributor are substitutes; the meter provider is real.
/// </summary>
public sealed class NotificationInboxReadTests
{
    private readonly INotificationInboxService _inbox = Substitute.For<INotificationInboxService>();
    private readonly INotificationMeterContributor _contributor = Substitute.For<INotificationMeterContributor>();
    private readonly FakeCurrentUserContext _caller = new();
    private readonly NotificationInboxRead _sut;

    public NotificationInboxReadTests()
    {
        _contributor.GetMetersAsync(default, default).ReturnsForAnyArgs([]);
        var caller = new NotificationsCaller(_caller, Substitute.For<IUserService>());
        _sut = new NotificationInboxRead(
            _inbox, new NotificationMeterProvider([_contributor], caller, NullLogger<NotificationMeterProvider>.Instance), caller);
    }

    [HumansFact]
    public async Task Read_Rows_ComeFromUnreadTab()
    {
        var userId = Guid.NewGuid();
        var older = Instant.FromUtc(2026, 4, 9, 9, 0);
        var newer = Instant.FromUtc(2026, 4, 10, 9, 0);
        _inbox.GetInboxAsync(userId, null, "all", "unread", Arg.Any<CancellationToken>())
            .Returns(new NotificationInboxResult
            {
                NeedsAttention =
                [
                    new NotificationRowDto
                    {
                        Title = "Consent review pending: Alice",
                        ActionUrl = "/Consent/ReviewQueue",
                        Priority = NotificationPriority.High,
                        Source = TestSources.Plain.Name,
                        Class = NotificationClass.Actionable,
                        CreatedAt = older,
                    },
                ],
                Informational =
                [
                    new NotificationRowDto
                    {
                        Title = "Welcome to Ice Crew",
                        Priority = NotificationPriority.Normal,
                        Source = TestSources.TeamUpdate.Name,
                        Class = NotificationClass.Informational,
                        CreatedAt = newer,
                        IsRead = true,
                    },
                ],
            });

        _caller.AsUser(userId);

        var snapshot = await _sut.GetUnreadInboxAsync();

        snapshot.Notifications.Should().BeEquivalentTo(new[]
        {
            new UnreadNotificationDto(newer, TestSources.TeamUpdate.Name, "Welcome to Ice Crew", null,
                NotificationPriority.Normal, NotificationClass.Informational, false),
            new UnreadNotificationDto(older, TestSources.Plain.Name, "Consent review pending: Alice", "/Consent/ReviewQueue",
                NotificationPriority.High, NotificationClass.Actionable, true),
        });
        snapshot.Meters.Should().BeEmpty();
    }

    [HumansFact]
    public async Task Read_Meters_AreViewersContributedOnes()
    {
        var userId = Guid.NewGuid();
        _caller.AsUser(userId);
        _inbox.GetInboxAsync(userId, null, "all", "unread", Arg.Any<CancellationToken>())
            .Returns(new NotificationInboxResult());
        _contributor.GetMetersAsync(userId, Arg.Any<CancellationToken>()).Returns(
        [
            new NotificationMeter { Title = "Ticket sync error", Count = 1, ActionUrl = "/Tickets", Audience = "Admins", Priority = 4 },
            new NotificationMeter { Title = "Failed Google sync events", Count = 2, ActionUrl = "/Google/SyncOutbox", Audience = "Admins", Priority = 7 },
        ]);

        var snapshot = await _sut.GetUnreadInboxAsync();

        snapshot.Meters.Should().BeEquivalentTo(new[]
        {
            new NotificationMeterDto("Failed Google sync events", 2, "/Google/SyncOutbox") { Priority = 7 },
            new NotificationMeterDto("Ticket sync error", 1, "/Tickets") { Priority = 4 },
        });
    }

    [HumansFact]
    public async Task Read_NoSignedInCaller_ReturnsNoRows()
    {
        _caller.AsNobody();

        var snapshot = await _sut.GetUnreadInboxAsync();

        snapshot.Notifications.Should().BeEmpty();
        await _inbox.DidNotReceiveWithAnyArgs().GetInboxAsync(default, default, default!, default!);
    }
}
