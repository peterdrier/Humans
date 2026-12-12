<!-- freshness:triggers
  src/Sections/Humans.Didit/**
  tests/Humans.Didit.Tests/**
-->
<!-- freshness:flag-on-change
  The Didit API version and fields read, what is never stored or logged, and when the fake replaces the real client.
-->

# Didit — Section Invariants

Vendor connector to [Didit](https://didit.me), a hosted ID check (document and selfie). It starts a session for a person and reads the session's decision server to server. It owns no tables and stores nothing it reads. Consumer: [YoungAdult](../../Humans.YoungAdult/Docs/YoungAdult.md).

## Concepts

- A **session** is one person's check: Humans creates it with the person's user id (`vendor_data`), their legal name as `expected_details`, our return URL (`callback`) and their language, then sends them to the session's `url`.
- A **decision** is Didit's answer for a session, mapped to `DiditDecision`: status (`Pending` = not started, in progress or in review; `Approved`; `Declined` = declined, abandoned or expired), the user id the session was started for, the document's birth date, and whether Didit flagged the name (`FULL_NAME_MISMATCH_WITH_PROVIDED`). The document's name is never read.

## API

Didit v3 (`https://verification.didit.me/v3/`), header `x-api-key`:

- `POST /v3/session/` — `workflow_id`, `vendor_data`, `callback`, `language`, `expected_details.first_name` / `last_name`; reads `session_id`, `url`.
- `GET /v3/session/{id}/decision/` — reads `status`, `vendor_data`, `id_verifications[0].date_of_birth`, `id_verifications[].warnings[].risk`. 404 is "no such session". A session id that is not a GUID is never sent.

## Configuration

`Didit:ApiKey` (sensitive) and `Didit:WorkflowId`, optional `Didit:BaseUrl`; declared on `/Debug/Configuration`. Both set: the real client. Otherwise a non-production host gets `FakeDiditService`, and Production keeps the real client, whose calls throw naming the missing key.

## Routing

`/Didit/Fake/{sessionId}` (`DiditFakeController`, GET + POST): the fake's stand-in for Didit's hosted page, where a tester sets the document's birth date, whether the name matches, and the decision, then returns to the caller's URL with `verificationSessionId` and `status`. 404 where the real client runs and for a session started by someone else. English only: it never serves a real member.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Signed-in member (test hosts only) | Plays their own fake session on `/Didit/Fake/{sessionId}` |

## Invariants

- Nothing read from Didit is stored or logged here; response bodies are parsed once into `DiditDecision` and dropped. A failed call throws `HttpRequestException` without the body.
- The fake keeps sessions in memory only, per process.
- The client never trusts the return URL: callers read the decision with `GetDecisionAsync`.

## Negative Access Rules

- A member **cannot** open or complete another person's fake session (404).
- Nobody can reach `/Didit/Fake` where the real client is configured (404).

## Triggers

- None.

## Cross-Section Dependencies

- None outbound beyond Base. **YoungAdult** calls `IDiditService`.

## Architecture

**Owning services:** `DiditClient` (typed `HttpClient`) or `FakeDiditService`, both `internal`
**Owned tables:** none
**Status:** (A) Migrated: born in its own project, 2026-12-11 (peterdrier/Humans#2899).

### Public contract

| Public interface | Methods | Notes |
|---|---:|---|
| `IDiditService` | 2 | `StartAsync(request)` / `GetDecisionAsync(sessionId)`; boundary types `DiditSessionRequest`, `DiditSession`, `DiditDecision`, `DiditStatus`, never Didit's wire JSON |
