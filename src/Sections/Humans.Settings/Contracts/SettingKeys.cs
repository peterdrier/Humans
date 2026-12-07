namespace Humans.Settings.Contracts;

public static class SettingKeys
{
    public const string IsEmailSendingPaused = "IsEmailSendingPaused";
    public const string DriveActivityMonitorLastRunAt = "DriveActivityMonitor:LastRunAt";

    /// <summary>IANA id every event is read in; global, not per event. Absent means Europe/Madrid.</summary>
    public const string EventTimeZoneId = "Event:TimeZoneId";

    /// <summary>The model a language-model call uses when its caller names none; set on <c>/LLMs</c>.</summary>
    public const string LLMsDefaultModel = "LLMs:DefaultModel";

    /// <summary>The effort level sent with <see cref="LLMsDefaultModel"/>; set with it on <c>/LLMs</c>.</summary>
    public const string LLMsDefaultEffort = "LLMs:DefaultEffort";

    /// <summary>Google Drive folder id the Workgroups section creates each group's subfolder under.</summary>
    // Legacy read fallback; Workgroups saves new state in its own settings table.
    public const string WorkgroupsRootDriveFolderId = "Workgroups:RootDriveFolderId";
}
