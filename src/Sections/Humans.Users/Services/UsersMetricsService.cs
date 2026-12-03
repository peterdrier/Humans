using System.Diagnostics.Metrics;
using Humans.Base.Hosting;
using Humans.Users.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Users.Services;

internal sealed class UsersMetricsService : PolledGaugeService
{
    private static readonly Meter HumansMeter = new("Humans.Metrics");

    internal static readonly Counter<long> MembersSuspended = HumansMeter.CreateCounter<long>(
        "humans.members_suspended_total",
        description: "Total member suspensions");

    private volatile GaugeSnapshot _snapshot = GaugeSnapshot.Empty;

    public UsersMetricsService(IServiceScopeFactory scopeFactory, ILogger<UsersMetricsService> logger)
        : base(scopeFactory, logger)
    {
        HumansMeter.CreateObservableGauge(
            "humans.humans_total",
            observeValues: ObserveHumansTotal,
            description: "Total humans by status");

        HumansMeter.CreateObservableGauge(
            "humans.pending_volunteers",
            observeValue: () => _snapshot.PendingCount,
            description: "Accounts awaiting required profile names");

        HumansMeter.CreateObservableGauge(
            "humans.pending_deletions",
            observeValue: () => _snapshot.PendingDeletions,
            description: "Accounts scheduled for deletion");
    }

    private IEnumerable<Measurement<int>> ObserveHumansTotal()
    {
        var s = _snapshot;
        yield return new Measurement<int>(s.ActiveCount, new KeyValuePair<string, object?>("status", "active"));
        yield return new Measurement<int>(s.SuspendedCount, new KeyValuePair<string, object?>("status", "suspended"));
        yield return new Measurement<int>(s.PendingCount, new KeyValuePair<string, object?>("status", "pending"));
        yield return new Measurement<int>(s.InactiveCount, new KeyValuePair<string, object?>("status", "inactive"));
    }

    protected override async Task RefreshAsync()
    {
        using var scope = ScopeFactory.CreateScope();
        var userInfos = await scope.ServiceProvider.GetRequiredService<IUserService>()
            .GetAllUserInfosAsync().ConfigureAwait(false);

        int activeCount = 0, suspendedCount = 0, pendingCount = 0, inactiveCount = 0;
        foreach (var userInfo in userInfos)
        {
            if (userInfo.State == UserState.Active)
            {
                activeCount++;
            }
            else if (userInfo.State is UserState.Suspended or UserState.AdminSuspended)
            {
                suspendedCount++;
            }
            else if (userInfo.State == UserState.Bare)
            {
                pendingCount++;
            }
            else
            {
                inactiveCount++;
            }
        }

        _snapshot = new GaugeSnapshot
        {
            ActiveCount = activeCount,
            SuspendedCount = suspendedCount,
            PendingCount = pendingCount,
            InactiveCount = inactiveCount,
            PendingDeletions = userInfos.Count(u => u.DeletionScheduledFor != null)
        };
    }

    private sealed record GaugeSnapshot
    {
        public static readonly GaugeSnapshot Empty = new();

        public int ActiveCount { get; init; }
        public int SuspendedCount { get; init; }
        public int PendingCount { get; init; }
        public int InactiveCount { get; init; }
        public int PendingDeletions { get; init; }
    }
}
