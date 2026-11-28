<!-- freshness:triggers
  src/Sections/Humans.Pretix/Controllers/**
-->

# Pretix — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `PretixWebhookController` (`POST /Pretix/Webhook`) | Class | `AllowAnonymous` | pretix signs nothing, so the URL carries a shared secret in the query, compared in fixed time against the configured webhook secret; 503 while the secret is unset. `[IgnoreAntiforgeryToken]` on the POST |

The body is only a nudge: Tickets re-reads the order from pretix's API, so a forged or replayed call costs at most one extra read.
