using Humans.Base.Configuration;

namespace Humans.Email;

internal static class EmailCredentials
{
    internal static readonly CredentialSetup SmtpRelay = new()
    {
        Name = "SMTP relay login",
        CreateAt = "For the default host `smtp-relay.gmail.com`: [Google Admin](https://admin.google.com) → **Apps** → **Google Workspace** → **Gmail** → **Routing** → **SMTP relay service**. "
            + "A different `Email__SmtpHost` means that provider's own SMTP credentials.",
        Permissions =
        [
            new("Allowed senders: only addresses in my domains", "Mail goes out as `Email__FromAddress`."),
            new("Authentication: require SMTP authentication, or only the server's IP address", "With IP-only, leave `Email__Username` empty and Humans skips the login."),
        ],
        PermissionsNote = "The relay rule decides what the login may do. Humans connects on port 587 with STARTTLS and sends one recipient per message.",
        Steps =
        [
            "In Google Admin open the SMTP relay service setting and check the rule: allowed senders, and how it authenticates.",
            "With SMTP authentication: `Email__Username` is the address of a licensed Workspace user in the sending domain and `Email__Password` is that user's password.",
            "With IP-only: add the production server's public IP to the rule and leave both empty.",
            "Removing the login does not stop mail: `Email__SmtpHost` has a default, so Humans keeps sending without one.",
        ],
        Environments = "Production. Any other environment sends real mail whenever `Email__SmtpHost` is set, and logs instead only when it is blank. Whether QA and previews have a relay set is not verified.",
        Verify = "`/health` shows `smtp`: it connects and logs in without sending. A real send: **Send to me** on any message composer, then `/Email/EmailOutbox` (Admin) shows it sent or failed.",
        Unverified =
        [
            "Which relay and which authentication production uses: that is set in Coolify and Google Admin.",
            "Whether Google's relay accepts an app password for a user with 2-Step Verification.",
        ],
    };
}
