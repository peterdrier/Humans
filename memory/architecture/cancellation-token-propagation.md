---
name: cancellation-token-propagation
description: Web requests carry no cancel signal: controllers, view components, handlers and middleware take no `CancellationToken` and never read `RequestAborted`. Services, repositories and jobs keep theirs.
---

A web request carries no cancel signal. Controllers, view components, authorization handlers, filters
and middleware take no `CancellationToken` parameter, never read `HttpContext.RequestAborted`, and call
services without a token. A closed tab lets the request run to the end.

**Why:** at this scale, stopping a page load early saves nothing, and carrying the signal cost a lot:
catch filters carving out cancellation, writes torn halfway, and tests that only proved a token reached
a read.

**How to apply:**
- **Web layer: no token.** No `CancellationToken` parameters on actions, `InvokeAsync`, handlers or
  helpers, no `RequestAborted`. Where a service method a controller calls has a required token, make
  it optional (`CancellationToken ct = default`) rather than passing `CancellationToken.None`.
- **Services, repositories and jobs keep their token parameters.** Their callers outside the web layer
  (jobs, hosted services) still pass one.
- **Hangfire job tokens are live:** Hangfire 1.8.25 (`CoreBackgroundJobPerformer.SubstituteArguments`)
  replaces every queued `CancellationToken`, literal `None` included, with the server's shutdown token.
  Treat it as process-lifetime: keep it on reads, check it between units of work, and finish a started
  remote mutation (and its local bookkeeping) with `CancellationToken.None`. Enqueue with
  `CancellationToken.None` (expression trees can't use optional arguments).
- **Irreversible multi-step writes detach inside the service too:** once step 1 has committed at the
  vendor, use a local `CancellationToken.None` for the rest (a void-then-reissue at a ticket vendor, say).
- **A paid query is not a write.** A call that costs money but mutates nothing remote (translation) stays
  cancellable inside jobs.
- **Observing is not carrying:** middleware may read `RequestAborted` only to record that the client
  left (`ClientStatsMiddleware`), never to pass it on.
- **Tests pass no token** (xUnit1051 is off under `tests/`). Never write a test that cancels a read to
  prove the token reaches it. A test that a job or service finishes a started write with
  `CancellationToken.None` stays.

**Enforcement:** service interface methods that reach an external mutating call carry `[ExternalWrite]`
(`Humans.Base.Attributes`); analyzer **HUM0033** errors when a state-changing action passes a
request-scoped token to one.

**Related:** [`vendor-connectors-own-sections`](vendor-connectors-own-sections.md)
