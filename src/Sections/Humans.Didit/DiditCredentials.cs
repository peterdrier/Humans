using Humans.Base.Configuration;

namespace Humans.Didit;

internal static class DiditCredentials
{
    internal static readonly CredentialSetup ApiKey = new()
    {
        Name = "Didit API key and workflow",
        CreateAt = "[Didit Business Console](https://business.didit.me) → the live application → **Developers** → **API keys**.",
        Permissions =
        [
            new("Sessions: Write", "Start an under-26 identity check."),
            new("Sessions: Read", "Read the check when the member returns."),
            new("Decisions: Read", "Read the decision and the date of birth."),
        ],
        PermissionsNote = "A custom key with these three and everything else at None. Media is never read.",
        Steps =
        [
            "In the Business Console choose the live application. A key starting `sk_test_` is the sandbox and returns mock results.",
            "Open the workflow for ID document and selfie, with name matching on. Its id is `Didit__WorkflowId`.",
            "Create a custom key with the permissions above.",
            "Do not switch on \"Approved sessions only\": a declined check then reads as missing, and Humans records it as failed.",
            "An IP list is optional (20 entries at most) and must hold the production server's outbound IP. An expiry is optional: an expired key refuses every call.",
            "Copy the key at once. Didit shows the full secret once. Rotating gives a new secret and keeps the old one working for 24 hours.",
            "If the application lists allowed domains, add `https://humans.nobodies.team`, or starting a check fails.",
        ],
        Environments = "Production. Any other environment without both values runs a built-in fake. Whether QA and previews carry real values is not verified.",
        Verify = "No check in the app. It is proven by a member running the real under-26 check from `/Tickets/Buy` while a young-adult programme is open.",
        Unverified =
        [
            "The menu path to the workflow id in the console.",
            "Whether Sessions: Write also grants Sessions: Read. Tick both.",
        ],
    };
}
