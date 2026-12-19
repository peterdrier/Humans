using JetBrains.Annotations;

namespace Humans.Base.Configuration;

/// <summary>
/// Points the Assistant's Community FAQ at its own GitHub repo, kept separate from
/// the Humans code repo so content ships on its own cadence (not via the code prod-promotion
/// flow). Defaults to nobodies-collective/knowledge-base@main, a private repository, so a token
/// that can read it is required: this one, or GitHubSettings' when this is empty.
/// </summary>
[UsedImplicitly(ImplicitUseKindFlags.Assign, ImplicitUseTargetFlags.WithMembers)]
public sealed class CommunityFaqSettings
{
    public const string SectionName = "CommunityFaq";

    public string Owner { get; set; } = "nobodies-collective";
    public string Repository { get; set; } = "knowledge-base";
    public string Branch { get; set; } = "main";
    public string? AccessToken { get; set; }
}
