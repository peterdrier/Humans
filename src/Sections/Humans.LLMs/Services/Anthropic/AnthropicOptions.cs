namespace Humans.LLMs.Services.Anthropic;

internal sealed class AnthropicOptions
{
    public const string SectionName = "Anthropic";

    /// <summary>User-secrets locally, env var <c>Anthropic__ApiKey</c> in Coolify.</summary>
    public string ApiKey { get; set; } = string.Empty;

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);
}
