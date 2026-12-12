using AwesomeAssertions;
using Humans.Notifications.Contracts;
using Humans.Notifications.Services;
using Humans.Users.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Humans.Notifications.Tests.Services;

public class NotificationMeterProviderTests
{
    private readonly INotificationMeterContributor _meterContributor = Substitute.For<INotificationMeterContributor>();
    private readonly List<INotificationMeterContributor> _contributors;
    private readonly FakeCurrentUserContext _caller = new();
    private readonly IUserService _users = NotificationTestFixtures.StubUsers();
    private readonly NotificationMeterProvider _provider;

    public NotificationMeterProviderTests()
    {
        _meterContributor.GetMetersAsync(default, default).ReturnsForAnyArgs([]);
        _contributors = [_meterContributor];
        _provider = new NotificationMeterProvider(
            _contributors, new NotificationsCaller(_caller, _users), NullLogger<NotificationMeterProvider>.Instance);
    }

    [HumansFact]
    public async Task GetMetersAsync_MergesEveryContributor()
    {
        var viewerId = Guid.NewGuid();
        _caller.AsUser(viewerId);
        _meterContributor.GetMetersAsync(viewerId, Arg.Any<CancellationToken>())
            .Returns([Meter("Low", 3), Meter("Top", 10)]);
        var other = Substitute.For<INotificationMeterContributor>();
        other.GetMetersAsync(viewerId, Arg.Any<CancellationToken>()).Returns([Meter("Middle", 7)]);
        _contributors.Add(other);

        var meters = await _provider.GetMetersAsync();

        meters.Select(m => m.Title).Should().BeEquivalentTo("Top", "Middle", "Low");
    }

    [HumansFact]
    public async Task GetMetersAsync_MergedAccount_UsesSurvivorId()
    {
        var mergedId = Guid.NewGuid();
        var survivorId = Guid.NewGuid();
        _caller.AsUser(mergedId);
        _users.GetUserInfoAsync(mergedId, Arg.Any<CancellationToken>())
            .Returns(UserInfo.Create(new User { Id = survivorId }, [], [], null));
        _meterContributor.GetMetersAsync(survivorId, Arg.Any<CancellationToken>()).Returns([Meter("Survivor", 4)]);

        var meters = await _provider.GetMetersAsync();

        meters.Should().ContainSingle(m => m.Title == "Survivor");
    }

    [HumansTheory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task GetMetersAsync_NoSignedInCaller_AsksNoContributor(bool system)
    {
        if (system) _caller.AsSystem("job");
        else _caller.AsNobody();

        var meters = await _provider.GetMetersAsync();

        meters.Should().BeEmpty();
        await _meterContributor.DidNotReceiveWithAnyArgs().GetMetersAsync(default, default);
    }

    [HumansFact]
    public async Task GetMetersAsync_ContributorFails_OthersStillReport()
    {
        var viewerId = Guid.NewGuid();
        _caller.AsUser(viewerId);
        _meterContributor.GetMetersAsync(viewerId)
            .Returns(Task.FromException<IReadOnlyList<NotificationMeter>>(
                new InvalidOperationException("contributor unavailable")));
        var healthy = Substitute.For<INotificationMeterContributor>();
        healthy.GetMetersAsync(viewerId).Returns([Meter("Healthy section", 4)]);
        _contributors.Add(healthy);

        var meters = await _provider.GetMetersAsync();

        meters.Should().ContainSingle(m => m.Title == "Healthy section");
        _provider.Incomplete.Should().BeTrue();
    }

    private static NotificationMeter Meter(string title, int priority) =>
        new() { Title = title, Count = 1, ActionUrl = "/", Audience = "viewer", Priority = priority };
}
