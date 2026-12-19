using Humans.Base.Configuration;

namespace Humans.MailerLite;

internal static class MailerLiteCredentials
{
    internal static readonly CredentialSetup ApiKey = new()
    {
        Name = "MailerLite API token",
        CreateAt = "MailerLite → **Integrations** → **MailerLite API** → **Use** → **Generate new token**.",
        PermissionsNote = "MailerLite tokens have no scopes to pick: a token can do everything on the account. "
            + "Humans reads subscribers and groups, creates `Humans - …` groups, adds and removes subscribers in them, and sends GDPR forget requests.",
        Steps =
        [
            "Sign in to MailerLite as an account owner or admin who will stay: a user sees only their own tokens.",
            "Name the token, e.g. `Humans production`.",
            "Leave the IP restriction open, or allow only the production server's outbound IP. A wrong list refuses every call.",
            "Copy the token at once. MailerLite does not show it again.",
            "Set one variable, not both. `MailerLite__ApiKey` wins when both are set.",
        ],
        Environments = "Production. Not where demo data is used: demo data refuses to load while the key is set, because the sync would send demo people to MailerLite.",
        Verify = "`/MailerLite/Admin` → **Refresh** (Admin) re-reads subscribers and groups and reports a refused key. "
            + "It proves reads only; writing is proven by pushing one audience from the same page.",
        Unverified =
        [
            "Whether a token keeps working when the user who made it is removed.",
        ],
    };
}
