using Humans.Base.Configuration;

namespace Humans.Guide;

internal static class GuideCredentials
{
    internal static readonly CredentialSetup AccessToken = new()
    {
        Name = "GitHub token for the Guide",
        CreateAt = "Normally not made: left empty, the Guide uses `GitHub__AccessToken`. "
            + "Its own token: GitHub → **Settings** → **Developer settings** → **Personal access tokens** → **Fine-grained tokens** → **Generate new token**.",
        Permissions =
        [
            new("Contents: Read-only", "Read the guide pages and the assistant's feature and section documents from `nobodies-collective/Humans`."),
        ],
        PermissionsNote = "The repository is public, so it also works with no token at all, at GitHub's lower anonymous rate limit.",
        Steps =
        [
            "Only make one to give the Guide its own rate limit.",
            "Resource owner: `nobodies-collective`. Repository access: only `Humans`. Repository permissions: Contents, Read-only.",
            "Set an expiry and put the date in the calendar. Copy the token at once; GitHub shows it once.",
        ],
        Environments = "Every environment works without it. Which ones carry one is not verified.",
        Verify = "Open any `/Guide` page. `/health` shows `agent-grounding-docs`, which reads the same repository.",
    };
}
