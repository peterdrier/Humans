using Humans.Base.Configuration;

namespace Humans.HiEvents;

internal static class HiEventsCredentials
{
    internal static readonly CredentialSetup ApiKey = new()
    {
        Name = "Hi.Events API key",
        CreateAt = "Hi.Events → profile icon → **My Profile** → **Account** → **API keys** → **Create API key**.",
        Permissions =
        [
            new("Access level: Read and write", "Create, cancel, refund and anonymise orders; read events, products and orders."),
        ],
        PermissionsNote = "A key carries the rights of the user who makes it and no more. That user must be able to edit the event, see its financials and refund.",
        Steps =
        [
            "Sign in to our own Hi.Events (the Nobodies fork; stock Hi.Events and Hi.Events Cloud lack the checkout call) as a user who can edit the event and refund.",
            "Name the key; access level **Read and write**.",
            "Expiry: the default is 90 days. Choose no expiry, or put the date in the calendar.",
            "Confirm with your password and copy the key (`hie_…`) at once. It is shown once.",
            "`HiEvents__ApiUrl` must be set too and end in `/api`.",
        ],
        Environments = "Any environment where the key and `HiEvents__ApiUrl` are set. Which ones is not verified.",
        Verify = "`/Tickets/Admin/Platforms/hievents` → **Check** (Tickets Admin or Admin): tests the key, the event, its carrier products and the fork's checkout call. A 403 there means the key's user cannot edit the event.",
    };

    internal static readonly CredentialSetup WebhookSecret = new()
    {
        Name = "Hi.Events webhook signing secret",
        CreateAt = "Hi.Events → the event → **Webhooks** → **Add Webhook**.",
        PermissionsNote = "Not an API key. The webhook must send the order events: created, updated, marked as paid, refunded, cancelled.",
        Steps =
        [
            "On the event open **Webhooks** → **Add Webhook**: URL `https://<this environment's host>/HiEvents/Webhook`, with the order events above.",
            "Copy the signing secret at once. It is shown once after the webhook is created.",
        ],
        Environments = "Wherever the Hi.Events key is set.",
        Verify = "No check in the app tests the signature. A wrong secret answers Hi.Events' deliveries with 401 and a missing one with 503, visible in its webhook log.",
    };
}
