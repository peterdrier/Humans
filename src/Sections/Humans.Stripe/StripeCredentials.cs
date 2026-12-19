using Humans.Base.Configuration;

namespace Humans.Stripe;

/// <summary>
/// One entry per Stripe credential this section registers. Stripe's restricted-key editor finds a row by resource
/// name; a call added to a client needs its resource added here.
/// </summary>
internal static class StripeCredentials
{
    private const string RestrictedKeyRules =
        "A restricted key (`rk_live_…`), never a full secret key. Write includes Read. Grant nothing that pays out, transfers or edits customers.";

    private const string LabelsUnverified =
        "The exact button and row labels in Stripe's key editor. The resources are from Stripe's permissions reference and our own notes; search the editor by resource name.";

    internal static readonly CredentialSetup TicketsKey = new()
    {
        Name = "Stripe restricted key, Tickets account",
        CreateAt = "[Stripe Dashboard](https://dashboard.stripe.com/apikeys), switched to the **Tickets** account, live mode → **Developers** → **API keys** → **Create restricted key**.",
        Permissions =
        [
            new("Checkout Sessions: Write", "Create, read, list and expire Box Office ticket checkouts."),
            new("PaymentIntents: Read", "The payment behind a checkout, and the start-up probe."),
            new("Charges and Refunds: Write", "Refund a paid ticket order; read its charge and refunds.", IsVerified: false),
            new("Disputes: Read", "Chargeback totals."),
        ],
        PermissionsNote = RestrictedKeyRules + " The refund write is the one money-out permission Humans holds.",
        Steps =
        [
            "In the Stripe Dashboard switch to the Tickets account and to live mode.",
            "Name the key, e.g. `humans-boxoffice`.",
            "Set the four permissions above and leave every other row at None.",
            "Create it, pass the two-factor check, and copy the key at once. A live key is shown once.",
            "Permissions can be edited later (**⋯** → **Edit key**). **Rotate key** gives a replacement and keeps the old one valid for a grace period.",
        ],
        Environments = "Production with a live key; QA with a test-mode key on the shared test account. Whether previews carry one is not verified.",
        Verify = "`/Tickets/Admin/Platforms/boxoffice` → **Check** (Tickets Admin or Admin) lists checkouts with the key. "
            + "The start-up log also says \"Stripe Tickets key probe succeeded\" or names a missing permission. Neither can test the refund permission without refunding.",
        Unverified =
        [
            LabelsUnverified,
            "Stripe's permissions reference does not list the refund-create call. Our notes say \"Charges read, Refunds write\"; if the editor shows them as one row, set it to Write.",
        ],
    };

    internal static readonly CredentialSetup StoreKey = new()
    {
        Name = "Stripe restricted key, Store account",
        CreateAt = "[Stripe Dashboard](https://dashboard.stripe.com/apikeys), switched to the **Store** account, live mode → **Developers** → **API keys** → **Create restricted key**.",
        Permissions =
        [
            new("Checkout Sessions: Write", "Create, read, list and expire Store checkouts."),
        ],
        PermissionsNote = RestrictedKeyRules + " Store refunds are read through the organization key, not this one.",
        Steps =
        [
            "In the Stripe Dashboard switch to the Store account and to live mode.",
            "Name the key, e.g. `humans-store`.",
            "Set Checkout Sessions to Write and leave every other row at None.",
            "Create it and copy the key at once. A live key is shown once.",
        ],
        Environments = "Production and QA. Whether previews carry one is not verified.",
        Verify = "`/Store/Admin/Payments` (Store Admin, Finance Admin, Board or Admin) lists Store checkouts with the key and warns when the key or the webhook secret is missing.",
        Unverified =
        [
            LabelsUnverified,
            "Whether a checkout that sends its own product and price data needs a Products or Prices permission. Our notes say Checkout Sessions: Write alone is enough.",
        ],
    };

    internal static readonly CredentialSetup StoreWebhookSecret = new()
    {
        Name = "Stripe webhook signing secret, Store account",
        CreateAt = "[Stripe Dashboard](https://dashboard.stripe.com/webhooks), **Store** account → **Developers** → **Webhooks** → the endpoint for this environment → **Signing secret**.",
        PermissionsNote = "Not an API key, so no permissions. The endpoint must send exactly these events: "
            + "`checkout.session.completed`, `checkout.session.async_payment_succeeded`, `checkout.session.async_payment_failed`, `checkout.session.expired`.",
        Steps =
        [
            "If the endpoint exists, open it and reveal its signing secret (`whsec_…`). Otherwise add one: events from your account, the four events above, URL `https://<this environment's host>/Store/StripeWebhook`.",
            "Copy the signing secret. Each endpoint has its own, and test and live mode differ.",
        ],
        Environments = "Production and QA, set by hand. PR previews register their own endpoint at start-up and never set this variable.",
        Verify = "`/Store/Admin/Payments` warns \"Stripe webhook is not configured\" while it is unset. "
            + "Whether the secret is the right one shows only in Stripe: the endpoint's delivery log reads 400 for a wrong secret and 503 for a missing one.",
        Unverified =
        [
            "The payload style to pick when Stripe asks: the code parses classic snapshot events, so not thin events.",
        ],
    };

    internal static readonly CredentialSetup WebhookRegistrarKey = new()
    {
        Name = "Stripe restricted key for preview webhooks, Store account",
        CreateAt = "[Stripe Dashboard](https://dashboard.stripe.com/test/apikeys), **Store** account, test mode → **Developers** → **API keys** → **Create restricted key**.",
        Permissions =
        [
            new("Webhook Endpoints: Write", "Each preview registers its own Store webhook endpoint at start-up and deletes those of closed pull requests."),
        ],
        PermissionsNote = "This one permission only. The key can rewrite webhook endpoints, so it must never reach QA or production.",
        Steps =
        [
            "On the Store account, in test mode, create a restricted key with Webhook Endpoints: Write only.",
            "Copy the key.",
            "Deleting the endpoints of closed pull requests also needs `Stripe__WebhookCleanupOwner`, `Stripe__WebhookCleanupRepository` and `GitHub__AccessToken`; without them only the preview's own endpoint is replaced.",
        ],
        Environments = "PR previews only. Never QA or production.",
        Verify = "No button. A preview's start-up log says \"Auto-registered Stripe webhook …\", or that the key is missing its scope.",
        Unverified =
        [
            LabelsUnverified,
        ],
    };

    internal static readonly CredentialSetup OrgReadKey = new()
    {
        Name = "Stripe organization read key",
        CreateAt = "[Stripe Organization Dashboard](https://dashboard.stripe.com/org/api-keys/secret) → **API keys** → **Create secret key**, scope **Organization**.",
        Permissions =
        [
            new("Balance: Read", "Account balance and every balance transaction, for the nightly copy."),
            new("Balance transaction sources: Read", "The charge, refund or dispute behind each balance transaction.", IsVerified: false),
            new("Payouts: Read", "Payouts and what each one contains."),
            new("PaymentIntents: Read", "Find a payment by its reference; its fee."),
            new("Charges and Refunds: Read", "Charge and refund detail for Tickets and Store reconciliation.", IsVerified: false),
            new("Disputes: Read", "Chargebacks."),
        ],
        PermissionsNote = "Read only on every row; nothing that moves money. It reads every account in `Stripe:MirrorAccounts` that has no key of its own: Tickets, Buses and Store.",
        Steps =
        [
            "Open the Organization Dashboard, not one account.",
            "**API keys** → **Create secret key**. On the scope screen choose **Organization**: the scope cannot be changed later.",
            "Set the read permissions above and nothing else. Name it, e.g. `humans-mirror-read`.",
            "Create it and copy the key (`sk_org_live_…`) at once.",
            "The key cannot list the organization's accounts: a new account is added by id under `Stripe:MirrorAccounts`.",
        ],
        Environments = "Production and QA. Whether previews carry one is not verified.",
        Verify = "`/Stripe` → **Sync now** (Finance Admin or Admin); each account shows its own last sync and error. "
            + "`/Tickets/Admin/Platforms/boxoffice` → **Check** probes every read permission on the Tickets account.",
        Unverified =
        [
            LabelsUnverified,
            "\"Balance transaction sources\" is named in our notes but not in Stripe's public permissions reference. If the editor shows the row, set it to Read.",
        ],
    };

    internal static readonly CredentialSetup AccountReadKey = new()
    {
        Name = "Stripe read key of one mirrored account",
        CreateAt = "[Stripe Dashboard](https://dashboard.stripe.com/apikeys) of that account, live mode → **Developers** → **API keys** → **Create restricted key**. "
            + "For an account the organization key cannot read; today that is ICE.",
        Permissions =
        [
            new("Balance: Read", "Account balance and every balance transaction."),
            new("Balance transaction sources: Read", "The charge, refund or dispute behind each balance transaction.", IsVerified: false),
            new("Payouts: Read", "Payouts and what each one contains."),
        ],
        PermissionsNote = "Read only. The variable's name is whatever that account's `KeyVariable` says in `Stripe:MirrorAccounts`.",
        Steps =
        [
            "Whoever runs the account creates a restricted key on it with the read permissions above.",
            "Copy the key at once. A live key is shown once.",
        ],
        Environments = "Production and QA.",
        Verify = "`/Stripe` → **Sync now** (Finance Admin or Admin); the account's row shows its last sync and error.",
        Unverified =
        [
            LabelsUnverified,
            "Whether reading the source of a balance transaction also needs Charges and Refunds: Read and Disputes: Read on this key.",
        ],
    };
}
