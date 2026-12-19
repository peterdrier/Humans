using Humans.Base.Configuration;

namespace Humans.Pleo;

/// <summary>Kept beside <c>PleoClient</c>: a call added there needs its scope added here.</summary>
internal static class PleoCredentials
{
    internal static readonly CredentialSetup ApiKey = new()
    {
        Name = "Pleo API key",
        CreateAt = "[app.pleo.io](https://app.pleo.io/access) → **Settings** → **API Keys** → **Create API Key**. "
            + "Needs a Pleo Admin or Bookkeeper. If **API Keys** is missing, ask Pleo Support to enable Standalone API Keys.",
        Permissions =
        [
            new("accounting-entries:read", "Card spending for the sync, and the receipts on a Pleo entry."),
            new("accounts:read", "Chart of accounts.", IsVerified: false),
            new("categories:read", "Bookkeeping categories and the account each maps to."),
            new("users:read", "Cardholders."),
            new("company-balance:read", "Wallet balance for the reconciliation. Without it the whole sync fails."),
        ],
        PermissionsNote = "Read only. Humans never writes to Pleo, so tick no write scope.",
        Steps =
        [
            "Sign in to Pleo as an Admin or Bookkeeper of the Nobodies company.",
            "**Name**: say what and when, e.g. `Humans production 2026-12`.",
            "**Expiration**: take the longest offered and put the date in the calendar. An expired key stops every call.",
            "**Access level**: the Nobodies company.",
            "**Permissions**: tick all five scopes above before creating. A refusal names only the first missing scope, so a partial key fails one scope at a time.",
            "Create it and copy the key at once. Pleo shows it once and has no regenerate.",
            "`PLEO_COMPANY_ID` only changes with the company. To read it, call `GET https://external.pleo.io/v1/installations/me` with the key as the Basic username and no password: it is the UUID after `urn:pleo:company:`.",
        ],
        Environments = "Production. PR previews and local runs carry no key and the sync skips. Whether QA carries one is not verified.",
        Verify = "`/Pleo` → **Sync now** (Finance Admin or Admin). It worked when *Last sweep* is fresh with no error. "
            + "\"Categories could not be fetched\" means `categories:read` is missing; any other missing scope fails the sweep and is named in its error.",
        Unverified =
        [
            "The checkbox labels in Pleo's dialog. The scope names are from Pleo's API reference.",
            "`accounts:read` is Pleo's documented scope for its chart-of-accounts search. The code calls `/v1-beta/accounts:search`, which Pleo's public reference does not list.",
            "Whether a key's scopes can be changed after creation. Pleo's documentation does not say; make a new key.",
            "The expiration options the dialog offers.",
        ],
    };
}
