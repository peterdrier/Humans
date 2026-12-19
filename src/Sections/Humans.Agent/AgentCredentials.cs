using Humans.Base.Configuration;

namespace Humans.Agent;

internal static class AgentCredentials
{
    internal static readonly CredentialSetup CommunityFaqToken = new()
    {
        Name = "GitHub token for the Community FAQ",
        CreateAt = "Left empty, the assistant uses `GitHub__AccessToken`. "
            + "Its own token: GitHub → **Settings** → **Developer settings** → **Personal access tokens** → **Fine-grained tokens** → **Generate new token**.",
        Permissions =
        [
            new("Contents: Read-only", "Read the FAQ files from `nobodies-collective/knowledge-base`."),
        ],
        PermissionsNote = "That repository is private: with no token that can read it, the assistant's Community FAQ is silently empty.",
        Steps =
        [
            "Either add `knowledge-base` to the repositories of the `GitHub__AccessToken` token and leave this empty, or make a token for it alone.",
            "Resource owner: `nobodies-collective`. Repository access: only `knowledge-base`. Repository permissions: Contents, Read-only.",
            "Set an expiry and put the date in the calendar. Copy the token at once; GitHub shows it once.",
        ],
        Environments = "Wherever the assistant is switched on. Which environments those are is not verified.",
        Verify = "No check in the app. Ask the assistant a Community FAQ question; a token that cannot read the repository logs \"Community FAQ file … not found on GitHub\" in `/Debug/Logs`.",
    };
}
