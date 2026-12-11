namespace Humans.Didit.Services;

/// <summary>Server configuration only: <c>Didit:ApiKey</c>, <c>Didit:WorkflowId</c>, optional <c>Didit:BaseUrl</c>.</summary>
internal sealed class DiditOptions
{
    public const string SectionName = "Didit";

    public string ApiKey { get; set; } = "";

    /// <summary>The console workflow to run: ID document and selfie.</summary>
    public string WorkflowId { get; set; } = "";

    public string BaseUrl { get; set; } = "https://verification.didit.me/";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(WorkflowId);
}
