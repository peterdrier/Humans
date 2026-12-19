using Humans.Base.Configuration;

namespace Humans.BoxOffice;

internal static class BoxOfficeCredentials
{
    internal static readonly CredentialSetup WebhookSecret = new()
    {
        Name = "Stripe webhook signing secret, Box Office",
        CreateAt = "[Stripe Dashboard](https://dashboard.stripe.com/webhooks), **Tickets** account → **Developers** → **Webhooks** → the endpoint for this environment → **Signing secret**.",
        PermissionsNote = "Not an API key, so no permissions. The endpoint must send these eleven events: "
            + "`checkout.session.completed`, `checkout.session.async_payment_succeeded`, `checkout.session.async_payment_failed`, `checkout.session.expired`, "
            + "`charge.refunded`, `refund.updated`, `refund.failed`, "
            + "`charge.dispute.created`, `charge.dispute.closed`, `charge.dispute.funds_withdrawn`, `charge.dispute.funds_reinstated`.",
        Steps =
        [
            "If the endpoint exists, open it and reveal its signing secret (`whsec_…`). Otherwise add one: events from your account, the eleven events above, URL `https://<this environment's host>/BoxOffice/StripeWebhook`.",
            "Copy the signing secret. Each endpoint has its own, and test and live mode differ.",
        ],
        Environments = "Wherever Box Office sells; which environments those are is not verified. Without it, outcomes still arrive from the return page and a five-minute poll.",
        Verify = "`/Tickets/Admin/Platforms/boxoffice` → **Check** (Tickets Admin or Admin) says whether the secret is set, not whether it is right. "
            + "That shows only in Stripe: the endpoint's delivery log reads 400 for a wrong secret and 503 for a missing one.",
        Unverified =
        [
            "The payload style to pick when Stripe asks: the code parses classic snapshot events, so not thin events.",
        ],
    };
}
