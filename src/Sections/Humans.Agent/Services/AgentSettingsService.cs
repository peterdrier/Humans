using Humans.Audit.Contracts;
using Humans.Agent.Data;
using Humans.Agent.Services.Stores;
using NodaTime;
using Humans.Agent.Domain;

namespace Humans.Agent.Services;

internal sealed class AgentSettingsService(
    IAgentRepository repo,
    IAgentSettingsStore store,
    IClock clock,
    IAuditLogService audit)
    : IAgentSettingsService
{
    public AgentSettingsDto Current => ToDto(store.Current);

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        var row = await repo.GetSettingsAsync(cancellationToken);
        if (row is not null)
            store.Set(row);
    }

    public async Task UpdateAsync(Action<AgentSettings> mutator, Guid actorUserId, CancellationToken cancellationToken = default)
    {
        var row = await repo.UpdateSettingsAsync(mutator, clock.GetCurrentInstant(), cancellationToken);
        store.Set(row);
        await audit.LogAsync(AgentAuditActions.AgentSettingsUpdated, "AgentSettings", Guid.Empty,
            $"SettingsId={row.Id}; Enabled={row.Enabled}; " +
            $"DailyMessageCap={row.DailyMessageCap}; HourlyMessageCap={row.HourlyMessageCap}; " +
            $"DailyTokenCap={row.DailyTokenCap}; RetentionDays={row.RetentionDays}", actorUserId);
    }

    private static AgentSettingsDto ToDto(AgentSettings settings) =>
        new(
            settings.Enabled,
            settings.DailyMessageCap,
            settings.HourlyMessageCap,
            settings.DailyTokenCap,
            settings.RetentionDays,
            settings.UpdatedAt);
}
