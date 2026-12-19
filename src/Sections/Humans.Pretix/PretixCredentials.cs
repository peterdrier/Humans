using Humans.Base.Configuration;

namespace Humans.Pretix;

internal static class PretixCredentials
{
    internal static readonly CredentialSetup ApiToken = new()
    {
        Name = "pretix team API token",
        CreateAt = "pretix control panel → the organizer → **Teams** → the Humans team → **API tokens**. "
            + "On our own pretix, `deploy/pretix/bootstrap.py` creates the team, the token and the webhook and prints both values.",
        Permissions =
        [
            new("event.orders:read", "Order status, reconciliation."),
            new("event.orders:write", "Create orders at Humans prices, cancel, refund, erase buyer data."),
            new("event.settings.general:write", "Take the shop offline before the post-event data shred."),
            new("Limited to the events Humans sells", "Nothing organizer-wide is needed."),
        ],
        PermissionsNote = "pretix has one permission for changing orders, so this token can refund. It belongs in Humans' environment only.",
        Steps =
        [
            "On our own pretix, run `deploy/pretix/bootstrap.py` for the event as `deploy/pretix/README.md` describes, and copy the two values it prints.",
            "By hand: organizer → **Teams** → create or open the Humans team, set the permissions above and limit it to the events Humans sells.",
            "In the team's API tokens add a token and copy it at once. pretix does not show it again.",
            "`Pretix__BaseUrl` and `Pretix__Organizer` must be set too: pretix is live wherever all three are.",
        ],
        Environments = "Any environment where the token, `Pretix__BaseUrl` and `Pretix__Organizer` are all set. Which ones is not verified.",
        Verify = "`/Tickets/Admin/Platforms/pretix` → **Check** (Tickets Admin or Admin): reads the organizer, the event and its carrier products, and reports a missing webhook secret.",
        Unverified =
        [
            "How pretix's team form words these three permissions (view orders, change orders, change event settings). The names above are what `bootstrap.py` sets.",
            "Which permission pretix requires for the data-shred calls. Its public documentation names none.",
        ],
    };

    internal static readonly CredentialSetup WebhookSecret = new()
    {
        Name = "pretix webhook secret",
        CreateAt = "Made by us, not by pretix: a long random string, placed in the webhook URL in pretix → the organizer → **Webhooks**.",
        PermissionsNote = "Not an API key. pretix does not sign webhooks, so the secret travels in the URL and Humans compares it.",
        Steps =
        [
            "Generate a long random string (e.g. `openssl rand -hex 32`). `deploy/pretix/bootstrap.py` does this and the next step for you.",
            "pretix → organizer → **Webhooks** → create or edit the webhook: target URL `https://<this environment's host>/Pretix/Webhook?secret=<the string>`.",
            "Subscribe it to the order events: placed, paid, canceled, expired, modified, payment confirmed, and the five refund events.",
        ],
        Environments = "Wherever the pretix token is set.",
        Verify = "`/Tickets/Admin/Platforms/pretix` → **Check** reports a missing secret, not a wrong one. A wrong one answers pretix's deliveries with 404, visible in pretix's webhook log.",
    };
}
