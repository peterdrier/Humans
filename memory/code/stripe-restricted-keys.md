---
name: Stripe production keys must be Restricted API Keys (rk_*), never full secret keys
description: "HARD RULE. Production Stripe env vars hold a restricted `rk_live_*` key, never `sk_live_*`. A read-scoped `sk_org_*` key and test-mode `sk_test_*` are fine."
---

When configuring a Stripe API key for the Humans project in production, use a Restricted API Key (`rk_live_*`) scoped to exactly the operations the integration performs — never a full secret key (`sk_live_*`).

**Why:** Stripe's official guidance is that secret keys grant god-mode (refunds, payouts, charge modifications, customer writes, everything). A compromised secret key can move money out of the account before anyone notices. RAKs limit blast radius — a compromised RAK can do only what its scopes allow. For Humans specifically, refunds, payouts and chargebacks are dashboard-manual (`architecture/stripe-money-out.md`), so production keys hold no refund-write, payout or transfer scope.

An Organization API key (`sk_org_*`, used by the Stripe mirror as `STRIPE_ORG_READ_KEY`) is acceptable despite the `sk_` prefix: it is created with the same per-scope permissions, and the intent — least privilege, nothing that moves money — still holds (Peter, 2026-11-05). Scope it read-only.

**How to apply:** When adding a new Stripe-using env var, name it `STRIPE_<ACCOUNT>_KEY` (`STRIPE_TICKETS_KEY`, `STRIPE_STORE_KEY`) — one key per Stripe account, not per operation. Document the required permissions in `src/Sections/Humans.Stripe/StripeCredentials.cs` (shown at `/Debug/Configuration`) and the Configuration table of `src/Sections/Humans.Stripe/Docs/Stripe.md`, so the deploy step can configure the RAK correctly. Test mode (`sk_test_*`) is acceptable in `.claude/settings.local.json` and dev shells because Stripe's test-mode keys cannot move real money. The `StripeStartupSmokeService` makes a low-risk read against each configured key at boot and warns if the expected scope is missing — Stripe does not expose programmatic introspection of RAK scopes, so the probe is positive-confirmation only.

**Related:** `src/Sections/Humans.Stripe/Docs/Stripe.md` "Configuration", `architecture/stripe-money-out.md`.
