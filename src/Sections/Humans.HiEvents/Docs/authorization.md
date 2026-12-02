<!-- freshness:triggers
  src/Sections/Humans.HiEvents/Controllers/**
-->

# HiEvents — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `HiEventsWebhookController` (`POST /HiEvents/Webhook`) | Class | `AllowAnonymous` | Authenticated by the `Signature` header (HMAC-SHA256 of the body with `HIEVENTS_WEBHOOK_SECRET`); 401 on a bad signature, 503 while the secret is unset. `[IgnoreAntiforgeryToken]` on the POST |

Only `order.*` events nudge Tickets, which reads the order back from Hi.Events, so a replayed event does no harm.
