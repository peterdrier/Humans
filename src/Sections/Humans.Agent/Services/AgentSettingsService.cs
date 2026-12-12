using Humans.Audit.Contracts;
using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Users.Contracts;
using Humans.Agent.Data;
using Humans.Agent.Services.Stores;
using NodaTime;
using Humans.Agent.Domain;

namespace Humans.Agent.Services;

internal sealed class AgentSettingsService(
    IAgentRepository repo,
    IAgentSettingsStore store,
    IClock clock,
    IAuditLogService audit,
    ICurrentUserContext caller,
    IUserService users,
    ISystemRoleService roles)
    : IAgentSettingsService
{
    public AgentSettingsDto Current => ToDto(store.Current);

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        var row = await repo.GetSettingsAsync(cancellationToken);
        if (row is not null)
            store.Set(row);
    }

    public async Task UpdateAsync(Action<AgentSettings> mutator, CancellationToken cancellationToken = default)
    {
        var actorUserId = await RequireAdminAsync(cancellationToken);
        var row = await repo.UpdateSettingsAsync(mutator, clock.GetCurrentInstant(), cancellationToken);
        store.Set(row);
        await audit.LogAsync(AgentAuditActions.AgentSettingsUpdated, "AgentSettings", Guid.Empty,
            $"SettingsId={row.Id}; Enabled={row.Enabled}; " +
            $"DailyMessageCap={row.DailyMessageCap}; HourlyMessageCap={row.HourlyMessageCap}; " +
            $"DailyTokenCap={row.DailyTokenCap}; RetentionDays={row.RetentionDays}", actorUserId);
    }

    /// <summary>The signed-in Admin, checked on the survivor of a merged-away cookie.</summary>
    private async Task<Guid> RequireAdminAsync(CancellationToken ct)
    {
        var userId = caller.RequireUserId();
        userId = (await users.GetUserInfoAsync(userId, ct))?.Id ?? userId;
        if (!await roles.IsUserAdminAsync(userId, ct))
            throw new AccessDeniedException("Only an Admin does this.");
        return userId;
    }

    private static AgentSettingsDto ToDto(AgentSettings settings) => new(
        settings.Enabled,
        settings.DailyMessageCap,
        settings.HourlyMessageCap,
        settings.DailyTokenCap,
        settings.RetentionDays,
        settings.UpdatedAt);
}
