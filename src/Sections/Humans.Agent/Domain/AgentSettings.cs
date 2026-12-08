using NodaTime;

namespace Humans.Agent.Domain;

/// <summary>Singleton row (<c>Id = 1</c>). Mirrored in memory by <c>IAgentSettingsStore</c>.</summary>
internal sealed class AgentSettings
{
    public int Id { get; init; } = 1;

    public bool Enabled { get; set; }
    public int DailyMessageCap { get; set; } = 30;
    public int HourlyMessageCap { get; set; } = 10;
    public int DailyTokenCap { get; set; } = 50000;
    public int RetentionDays { get; set; } = 90;

    public Instant UpdatedAt { get; set; }
}
