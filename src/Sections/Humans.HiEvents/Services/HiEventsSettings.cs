namespace Humans.HiEvents.Services;

/// <summary>
/// <para>
/// <c>ApiUrl</c> ends in <c>/api</c>; <c>AppUrl</c> is the Hi.Events web app, for admin links to an order, and defaults
/// to <c>ApiUrl</c> without <c>/api</c> (the all-in-one image serves both).
/// </para>
/// </summary>
internal sealed class HiEventsSettings
{
    public const string SectionName = "HiEvents";

    public string ApiUrl { get; set; } = string.Empty;
    public string AppUrl { get; set; } = string.Empty;

    /// <summary>From <c>HIEVENTS_API_KEY</c>, never appsettings.</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>From <c>HIEVENTS_WEBHOOK_SECRET</c>, never appsettings.</summary>
    public string WebhookSecret { get; set; } = string.Empty;

    /// <summary>The API address and key are set.</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiUrl) && !string.IsNullOrWhiteSpace(ApiKey);

    /// <summary>The API root, or null when unset.</summary>
    public Uri? ApiBaseUri => string.IsNullOrWhiteSpace(ApiUrl) ? null : new Uri(ApiUrl.TrimEnd('/') + "/", UriKind.Absolute);

    /// <summary><c>AppUrl</c>, or <c>ApiUrl</c> without <c>/api</c>; null when both are unset.</summary>
    public Uri? AppBaseUri =>
        string.IsNullOrWhiteSpace(AppUrl) && string.IsNullOrWhiteSpace(ApiUrl)
            ? null
            : new Uri((!string.IsNullOrEmpty(AppUrl)
                ? AppUrl.TrimEnd('/')
                : ApiUrl.TrimEnd('/') is var api && api.EndsWith("/api", StringComparison.OrdinalIgnoreCase)
                    ? api[..^4]
                    : api) + "/", UriKind.Absolute);
}
