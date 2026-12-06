using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using NodaTime;
using Humans.Base.Interfaces;

namespace Humans.Web.Services;

/// <inheritdoc cref="IUserActivityTracker"/>
public sealed class UserActivityTracker : IUserActivityTracker
{
    private static readonly Meter HumansMeter = new("Humans.Metrics");

    private readonly IClock _clock;
    private readonly ConcurrentDictionary<Guid, Instant> _lastSeen = new();

    public UserActivityTracker(IClock clock)
    {
        _clock = clock;
        HumansMeter.CreateObservableGauge(
            "humans.active_users",
            observeValues: ObserveActiveUsers,
            description: "Distinct users with an authenticated request in the trailing window. In-memory only; resets on process restart.");
    }

    public void Touch(Guid userId)
    {
        var now = _clock.GetCurrentInstant();
        _lastSeen[userId] = now;
    }

    public int CountActiveWithin(Duration window)
    {
        var cutoff = _clock.GetCurrentInstant() - window;
        var count = 0;
        foreach (var lastSeen in _lastSeen.Values)
        {
            if (lastSeen > cutoff) count++;
        }
        return count;
    }

    private IEnumerable<Measurement<int>> ObserveActiveUsers()
    {
        yield return new Measurement<int>(
            CountActiveWithin(Duration.FromMinutes(5)), new KeyValuePair<string, object?>("window", "5m"));
        yield return new Measurement<int>(
            CountActiveWithin(Duration.FromHours(1)), new KeyValuePair<string, object?>("window", "1h"));
        yield return new Measurement<int>(
            CountActiveWithin(Duration.FromHours(24)), new KeyValuePair<string, object?>("window", "24h"));
    }
}
