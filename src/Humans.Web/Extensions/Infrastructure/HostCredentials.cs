using Humans.Base.Configuration;

namespace Humans.Web.Extensions.Infrastructure;

/// <summary>Setup instructions for the credentials the host itself reads; a section's own live in that section.</summary>
internal static class HostCredentials
{
    internal static readonly CredentialSetup GitHubToken = new()
    {
        Name = "GitHub token",
        CreateAt = "GitHub → your avatar → **Settings** → **Developer settings** → **Personal access tokens** → **Fine-grained tokens** → **Generate new token**.",
        Permissions =
        [
            new("Contents: Read-only", "Legal documents, statutes and ticket rules from `nobodies-collective/legal`; the Guide and Community FAQ when they have no token of their own."),
            new("Pull requests: Read-only", "Show a linked pull request on a Governance agenda item; let PR previews find closed pull requests."),
            new("Metadata: Read-only", "The `/health` check. GitHub adds it by itself."),
            new("Repository: `nobodies-collective/legal`", "Public. Legal sync, statutes, ticket rules, health check."),
            new("Repository: `nobodies-collective/knowledge-base`", "Private. The assistant's Community FAQ, unless `CommunityFaq__AccessToken` is set."),
            new("Repository: each private repository a Governance agenda links pull requests from", "Without it the agenda shows the plain link."),
            new("Repository: `nobodies-collective/Humans`", "Public. Only PR previews need it, for the Stripe webhook clean-up."),
        ],
        PermissionsNote = "Read only, on selected repositories. Public repositories also work with no token, at GitHub's anonymous limit of 60 calls an hour.",
        Steps =
        [
            "Sign in to GitHub as a user who can see every repository above.",
            "Resource owner: `nobodies-collective`, not your own account.",
            "Repository access: **Only select repositories**, with the repositories above.",
            "Repository permissions: Contents and Pull requests, both Read-only.",
            "Set an expiry and put the date in the calendar: an expired token fails every sync until replaced.",
            "Generate it and copy the token at once; GitHub shows it once. If the organization requires approval, it reads only public data until an owner approves it.",
        ],
        Environments = "One token can serve production, QA and previews. Which of them carry it is not verified.",
        Verify = "`/health` shows `github`, with whether the call was authenticated and the calls left. "
            + "A real read: sync one document from `/Legal/Admin/Documents` (Board or Admin).",
        Unverified =
        [
            "Which repositories Governance agendas link pull requests from.",
            "The organization's rules on token approval and maximum lifetime.",
        ],
    };

    internal static readonly CredentialSetup GoogleSignIn = new()
    {
        Name = "Google sign-in OAuth client",
        CreateAt = "[Google Cloud Console](https://console.cloud.google.com/auth/clients) → **Google Auth Platform** → **Clients** → **Create client** → **Web application**.",
        Permissions =
        [
            new("Scopes: `openid`, `email`, `profile`", "Who signed in. No Google data is read afterwards."),
            new("Audience: External, published to production", "Any Google account may sign in. Left in Testing, only listed test users can."),
            new("Authorised redirect URI: `https://humans.nobodies.team/signin-google`", "The production client."),
            new("Authorised redirect URI: `https://humans.n.burn.camp/signin-google`", "The QA client."),
        ],
        PermissionsNote = "One client per environment: Google matches the redirect URI exactly and allows no wildcard, so PR previews cannot use Google sign-in and use dev login.",
        Steps =
        [
            "In the Cloud project open **Google Auth Platform**. A new project first needs **Branding** (app name, support email, the domains `nobodies.team` and `burn.camp`), **Audience** (External, then publish) and **Data access** (the three scopes).",
            "Name the client, e.g. `Humans production`.",
            "Add this environment's redirect URI from the list above. No JavaScript origins are needed.",
            "Copy the client id and the client secret at once: Google shows the secret in full only when it is created.",
            "To replace only the secret, open the existing client and add a new secret; the client id stays.",
        ],
        Environments = "Production and QA, one client each. PR previews use dev login.",
        Verify = "`/Account/Login` shows the Google button only when both values are set; signing in with it is the test. A wrong redirect URI is reported on Google's own page, not in Humans.",
        Unverified =
        [
            "That the Cloud Console lets a client hold two secrets at once while one is replaced.",
        ],
    };

    internal static readonly CredentialSetup Database = new()
    {
        Name = "Database connection string",
        CreateAt = "Not a vendor key: the PostgreSQL database of this environment, in Coolify.",
        PermissionsNote = "The database user must own the database: Humans creates and migrates its own tables at start-up.",
        Steps =
        [
            "The value is `Host=<host>;Database=<database>;Username=<user>;Password=<password>`.",
            "PR previews are not set by hand: `docker-entrypoint.sh` builds theirs from `DB_PASSWORD`, one database per pull request.",
        ],
        Environments = "Production and QA. Previews build their own.",
        Verify = "Humans does not start without a working one. Once up, `/Debug/Database` shows the migration state.",
        Unverified =
        [
            "Where Coolify shows the host, user and password of the database.",
        ],
    };
}
