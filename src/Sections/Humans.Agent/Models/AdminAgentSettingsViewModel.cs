using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Humans.Agent.Models;

internal sealed class AdminAgentSettingsViewModel
{
    [BindRequired]
    public bool Enabled { get; set; }

    [BindRequired]
    public int DailyMessageCap { get; set; }

    [BindRequired]
    public int HourlyMessageCap { get; set; }

    [BindRequired]
    public int DailyTokenCap { get; set; }

    [BindRequired]
    public int RetentionDays { get; set; }
}
