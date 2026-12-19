using System.Diagnostics.Metrics;
using Humans.Base.Authorization;
using Humans.Base.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Google.Services;

internal sealed class GoogleMetricsService : PolledGaugeService
{
    private static readonly Meter HumansMeter = new("Humans.Metrics");

    internal static readonly Counter<long> SyncOperations = HumansMeter.CreateCounter<long>(
        "humans.sync_operations_total",
        description: "Total Google sync operations");

    private volatile GaugeSnapshot _snapshot = GaugeSnapshot.Empty;

    public GoogleMetricsService(
        IServiceScopeFactory scopeFactory, ISystemCallerScope systemCaller, ILogger<GoogleMetricsService> logger)
        : base(scopeFactory, systemCaller, logger)
    {
        HumansMeter.CreateObservableGauge(
            "humans.google_resources",
            observeValue: () => _snapshot.GoogleResources,
            description: "Total Google resources");

        HumansMeter.CreateObservableGauge(
            "humans.google_sync_outbox_pending",
            observeValue: () => _snapshot.PendingOutboxEvents,
            description: "Unprocessed Google sync outbox events");
    }

    protected override async Task RefreshAsync()
    {
        using var scope = ScopeFactory.CreateScope();
        var teamResourceService = scope.ServiceProvider.GetRequiredService<ITeamResourceManagement>();
        var googleSyncService = scope.ServiceProvider.GetRequiredService<IGoogleSyncManagement>();

        var googleResources = await teamResourceService.GetResourceCountAsync();
        var pendingOutboxEvents = await googleSyncService.GetPendingSyncEventCountAsync();

        _snapshot = new GaugeSnapshot
        {
            GoogleResources = googleResources,
            PendingOutboxEvents = pendingOutboxEvents,
        };
    }

    private sealed record GaugeSnapshot
    {
        public static readonly GaugeSnapshot Empty = new();

        public int GoogleResources { get; init; }
        public int PendingOutboxEvents { get; init; }
    }
}
