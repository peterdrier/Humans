<!-- freshness:triggers
  src/Sections/Humans.BoxOffice/Controllers/**
-->

# BoxOffice — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `BoxOfficeStripeWebhookController` (`POST /BoxOffice/StripeWebhook`) | Class | `AllowAnonymous` | Authenticated by the `Stripe-Signature` header against the Box Office webhook secret; 400 on a bad signature, 503 while the Tickets key or the secret is unset. `[IgnoreAntiforgeryToken]` on the POST |

The webhook is only a nudge: Tickets reads the checkout session back from Stripe, so a replayed call changes nothing.
