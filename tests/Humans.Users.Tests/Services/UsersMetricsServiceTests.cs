using System.Diagnostics.Metrics;
using System.Reflection;
using AwesomeAssertions;
using Humans.Users.Contracts;
using Humans.Users.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Humans.Users.Tests.Services;

public class UsersMetricsServiceTests
{
    [HumansFact]
    public async Task StatusGauges_CountByAccountState()
    {
        var humans = Enum.GetValues<UserState>().Append(UserState.Active)
            .Select(state => UserInfo.Create(
                new User { Id = Guid.NewGuid(), Email = "human@example.com", State = state, BurnerName = "Human", FirstName = "First", LastName = "Last" }, [], [],
                UserFixtures.Profile()))
            .ToList();
        var users = Substitute.For<IUserService>();
        users.GetAllUserInfosAsync(Arg.Any<CancellationToken>()).Returns(humans);
        using var provider = new ServiceCollection()
            .AddSingleton(users).BuildServiceProvider();
        var totals = new Dictionary<string, int>(StringComparer.Ordinal);
        var pendingVolunteers = -1;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, observer) =>
        {
            if (instrument.Meter.Name is "Humans.Metrics"
                && instrument.Name is "humans.humans_total" or "humans.pending_volunteers")
                observer.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<int>((instrument, value, tags, _) =>
        {
            if (instrument.Name is "humans.pending_volunteers")
                pendingVolunteers = value;
            else
                foreach (var tag in tags)
                    if (tag.Key is "status") totals[(string)tag.Value!] = value;
        });
        listener.Start();
        using var service = new UsersMetricsService(
            provider.GetRequiredService<IServiceScopeFactory>(), new TestCallerContext(new HttpContextAccessor()),
            NullLogger<UsersMetricsService>.Instance);

        await (Task)typeof(UsersMetricsService)
            .GetMethod("RefreshAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(service, null)!;
        listener.RecordObservableInstruments();

        totals.Should().BeEquivalentTo(new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["active"] = 2,
            ["pending"] = 1,
            ["suspended"] = 2,
            ["inactive"] = 4,
        });
        pendingVolunteers.Should().Be(1);
    }
}
