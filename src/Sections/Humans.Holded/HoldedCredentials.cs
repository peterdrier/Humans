using Humans.Base.Configuration;

namespace Humans.Holded;

/// <summary>Kept beside <c>HoldedClient</c>: a call added there needs its scope added here.</summary>
internal static class HoldedCredentials
{
    internal static readonly CredentialSetup ApiKey = new()
    {
        Name = "Holded API token (v2)",
        CreateAt = "Holded → **Settings** → **Developers** → **Credentials** → **Add API Token**. "
            + "Needs a paid Holded plan and a user who can open the Developers section.",
        Permissions =
        [
            new("accounting:chart-of-accounts.read", "Chart of accounts and account balances."),
            new("accounting:daily-ledger.read", "Ledger copy: balances, creditor statements, reconciliation."),
            new("accounting:daily-ledger.write", "Journal entries for SEPA payouts and Pleo bookings."),
            new("accounting:expenses-accounts.read", "Look up an expense account before creating it."),
            new("accounting:expenses-accounts.write", "Create expense accounts: workgroup budget accounts, Pleo."),
            new("accounting:purchases.read", "Purchase documents: reconciliation, duplicates, approval state."),
            new("accounting:purchases.write", "Push expense reports and Pleo purchases; attach receipts, approve, pay, delete duplicates."),
            new("accounting:banks.read", "Bank movements for SEPA and Store matching."),
            new("accounting:banks.write", "Reconcile bank movements."),
            new("accounting:payments.write", "Book a Store payment against a contact."),
            new("contacts:contacts.read", "Contact copy and live contact reads."),
            new("contacts:contacts.write", "Create, update and delete creditor and invoice contacts."),
            new("sales:invoices.read", "Read Store invoices and their PDF."),
            new("sales:invoices.write", "Issue, approve, send and pay Store invoices."),
            new("sales:receipts.read", "Read Store sales receipts and their PDF."),
            new("sales:receipts.write", "Issue, approve, send and pay Store sales receipts."),
            new("developers:usage.read", "The call-usage meter on `/Holded`."),
        ],
        PermissionsNote = "All seventeen, read and write ticked separately: Holded lists them as separate scopes. "
            + "Names are from [Holded's API reference](https://api.holded.com/openapi/api2.json).",
        Steps =
        [
            "Sign in to Holded as a user with Developers access.",
            "Name the token, e.g. `humans-production`.",
            "Tick every scope above before creating. A token gets only what is ticked; it does not inherit your own role.",
            "Create it and copy the token at once. Holded shows it once and masks it afterwards.",
        ],
        Environments = "Production. PR previews and local runs carry no key and skip Holded work. Whether QA carries one is not verified.",
        Verify = "`/Holded` → **Sync now** (Finance Admin or Admin) proves the purchases, contacts, ledger and chart read scopes; **Refresh usage** proves `developers:usage.read`. "
            + "The write scopes have no dry run, so each is proven by its own action:\n\n"
            + "- Save a workgroup budget account: `accounting:expenses-accounts.write`\n"
            + "- Push an expense report: `accounting:purchases.write`\n"
            + "- Book at `/Finance/Sepa`: `accounting:daily-ledger.write`, `accounting:banks.*`\n"
            + "- Issue a Store invoice: `sales:*`, `accounting:payments.write`\n\n"
            + "A missing scope shows as \"Humans' Holded key lacks …\" on the page that made the call.",
        Unverified =
        [
            "How Holded's dialog labels and groups the scopes.",
            "Whether a token's scopes can be edited after creation, and whether tokens expire. Holded's documentation says neither; make a new token.",
            "Whether a write scope also grants its read scope.",
        ],
    };
}
