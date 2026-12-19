using Humans.Base.Configuration;

namespace Humans.Google;

/// <summary>
/// Derived from the scopes and calls of the Workspace clients under <c>Services/Workspace</c>: a call added there
/// needs its API, role or sharing rule added here.
/// </summary>
internal static class GoogleCredentials
{
    internal static readonly CredentialSetup ServiceAccount = new()
    {
        Name = "Google Workspace service account key",
        CreateAt = "[Google Cloud Console](https://console.cloud.google.com/iam-admin/serviceaccounts) → **IAM & Admin** → **Service Accounts** → the account → **Keys** → **Add key** → **Create new key** → **JSON**. "
            + "Its roles are given in [Google Admin](https://admin.google.com) → **Account** → **Admin roles**.",
        Permissions =
        [
            new("API: Google Drive API", "Read and change sharing on team folders, create subfolders, restrict inherited access.", IsVerified: false),
            new("API: Google Drive Activity API", "Spot sharing changes made outside Humans.", IsVerified: false),
            new("API: Admin SDK API", "List and manage `@nobodies.team` accounts, group members, backup codes.", IsVerified: false),
            new("API: Cloud Identity API", "Create and look up team Google Groups; the health check."),
            new("API: Groups Settings API", "Read and correct each group's settings.", IsVerified: false),
            new("API: Cloud Translation API", "Translate survey and assembly-vote text. Needs billing on the project."),
            new("Admin role: Groups Admin", "Create groups, manage members and group settings.", IsVerified: false),
            new("Admin role: User Management Admin", "List, create, suspend and reactivate accounts; reset passwords; backup codes.", IsVerified: false),
            new("Shared Drive role: Manager", "On every Shared Drive that holds team folders. Lower roles cannot restrict inherited access.", IsVerified: true),
        ],
        PermissionsNote = "The account acts as itself: no domain-wide delegation, no scope list to authorise, no Cloud IAM roles. "
            + "The code asks for its OAuth scopes itself; access comes from the enabled APIs, the two admin roles and the Shared Drive sharing.",
        Steps =
        [
            "In the Cloud project enable the six APIs above (**APIs & Services** → **Library**) and link a billing account.",
            "Reuse the existing service account: a new key on it keeps its roles and sharing. Only a new account needs the next two steps.",
            "New account only: in Google Admin → **Account** → **Admin roles**, open **Groups Admin** → **Assign service accounts** and enter its email; the same for **User Management Admin**.",
            "New account only: add its email as **Manager** on each Shared Drive that holds team folders.",
            "Create the JSON key. The file downloads once and cannot be fetched again.",
            "Put the whole JSON, on one line, in `GoogleWorkspace__ServiceAccountKeyJson`. It wins over `GoogleWorkspace__ServiceAccountKeyPath`, which needs the file inside the container.",
            "`GoogleWorkspace__CustomerId` is in Google Admin → **Account** → **Account settings**; it and `GoogleWorkspace__Domain` have working defaults for Nobodies.",
        ],
        Environments = "Production. Whether QA and previews carry a key is not verified. Demo data refuses to load where the key is set and any sync is switched on.",
        Verify = "`/health` shows `google-workspace`, which proves Cloud Identity only. The rest by page, all Admin: `/Google/AllGroups` (groups), `/Google/Accounts` (accounts), "
            + "**Check Group Settings** on `/Google`, a sync preview there (Drive sharing and group members), and **Check Drive Activity Now** on `/Audit`. Translation has no check: translate a survey. "
            + "Once they pass, delete the old key on the service account's **Keys** tab.",
        Unverified =
        [
            "The API names as the Cloud Console's library lists them, apart from Cloud Identity and Cloud Translation.",
            "That Groups Admin alone covers member changes and Groups Settings, and that User Management Admin covers suspending and backup codes. They are the roles this deployment runs with.",
            "An organization policy can block creating service-account keys (`iam.disableServiceAccountKeyCreation`); it then needs an exemption.",
        ],
    };
}
