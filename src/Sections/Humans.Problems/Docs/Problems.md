<!-- freshness:triggers
  src/Sections/Humans.Problems/**
  tests/Humans.Problems.Tests/**
-->
<!-- freshness:flag-on-change
  Caller authorization, failure isolation, local links and the AdminProblems slot.
-->

# Problems - Section Invariants

Live exceptions an authorized operator can investigate from the Admin dashboard.
The approved behavior is in the [notification board design](../../Humans.Notifications/Docs/features/notification-board.md).

## Concepts

- A **Problem** exists only while its owning section returns it. Its stable key contains
  a section prefix; text names the condition and owner, with one local repair link.
- An **incomplete result** retains healthy rows and says checks are unavailable. It never
  claims all clear. Failure details stay in logs.

## Data Model

Tableless orchestrator: no stored rows, personal data, acknowledgement or dismissal.

## Actors & Roles

Operators enter through the existing Admin Shell; each owner narrows eligibility.

## Invariants

- Read contributors sequentially on dashboard reads, without polling or persistence.
- Deduplicate by ordinal key, log duplicates, sort severity descending then key.
- Omit invalid keys and nonlocal destinations; mark the result incomplete.
- The dashboard supplies no request token. Pass service tokens through to contributors and isolate unrelated failures.
- Render encoded text. Hide the panel only when all checks succeed with no rows.

## Negative Access Rules

The Shell keeps `AnyAdminRole` on `/Admin`. Each contributor authorizes the current
caller before loading its data, returning empty for ordinary denial, nobody or a
system caller. The repair destination independently authorizes its operation.
A denied check cannot create an incomplete warning. A failed eligible check can.

## Triggers

Dashboard reads collect current problems. No mutation, job or delivery is triggered.

## Cross-Section Dependencies

Only Base. `ProblemsProvider` is a scoped `IOrchestrator` over `IProblemsFanout`;
participating sections reference this section's Contracts. There is no contributor
list and no Notifications dependency. `Section` contributes the internal view component
to `ChromeSlots.AdminProblems`; the Shell renders that slot before its existing content.

## GDPR

No persistence or user identifiers. Owners must return safe display copy and must not
include departed people's identity or departure reasons.

## Caching

No cache. Each dashboard read sees current contributions; section data caches stay
with the owner and must remain independent of the viewer.

## Tests

`Humans.Problems.Tests`: failure isolation, deduplication, severity order, local links
and empty results. Owning sections test their authorization and conditions.

## Architecture

Tableless section. `ProblemsProvider` is the scoped orchestrator; the view component
formats its results. No owned tables, repository or cache.

### Public contract

`Contracts/IProblemsFanout.GetProblemsAsync(CancellationToken)` returns the caller's
visible problems. `Problem` carries key, section label, `TileSeverity`, description,
action label and local destination. Contributors own their keys and registrations.
