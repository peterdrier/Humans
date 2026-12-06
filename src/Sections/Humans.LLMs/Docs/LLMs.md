<!-- freshness:triggers
  src/Sections/Humans.LLMs/**
-->
<!-- freshness:flag-on-change
  The caller register (who sends what to Anthropic), the call log's no-prompt rule, and how out-of-credit is detected.
-->

# LLMs — Section Invariants

The language-model connector: the one Anthropic client every section calls through, and a log of every call so
`/LLMs` shows who uses the model, how much, and when credit runs out.

## Concepts

- A **caller** is the feature making a call, named by the `Caller` string on each `LLMRequest` (e.g. `Agent`).
- A **call** is one streamed model request. Its **outcome** is Succeeded, Refused (stop reason `refusal`),
  OutOfCredit (Anthropic refused it for billing), Failed (any other provider or transport failure) or Interrupted (the
  caller stopped reading before the response ended).
- **Out of credit**: Anthropic has no balance endpoint, even for admin keys, so the app knows only once a call is
  refused with HTTP 402 / `billing_error`, or with HTTP 400 whose message says the credit balance is too low. It stays
  flagged until the model next answers a call (succeeded or refused); interrupted or failed calls leave it as it is.
- The **default model** is the model a request gets when its `Model` is null. It is the `LLMs:DefaultModel` setting,
  set on `/LLMs`; unset, it is `claude-sonnet-5-5`. The Agent still keeps its own model setting.

## Data Model (`LLMsDbContext`, history `__EFMigrationsHistory_LLMs`)

| Table | Content |
|---|---|
| `llm_calls` | id, caller, model, started at, duration, input / output / cache-read / cache-write tokens, outcome, error code |

No prompt, no response, no user id: the error is the provider's error type or the exception's type name, never a
message (messages can quote the prompt). No personal data, so no GDPR contributor. Sentinel table: `llm_calls`.

## Callers

The register of every caller and what it sends to Anthropic. A new caller adds its row here in the same PR.

| Caller | Sends | Doc |
|---|---|---|
| `Agent` | The help assistant's system prompt and tools, the asking member's context (display name, locale, tier, account state, roles, team names, pending consents, open ticket and shift ids) and the conversation | `Humans.Agent/Docs/Agent.md` |
| `Surveys` | One survey draft in its default language (title, introduction, every question with its type, options, scale labels, required and show-if) and the audience as counts and facts: recipient count, team count, who reads named answers as a count, how many of them coordinate recipients, recipient languages. No names, no user ids, no answers | `Humans.Surveys/Docs/Surveys.md` |

## Routing

- `/LLMs` — the last 30 days: calls and tokens per caller and model, calls that did not succeed, calls per day in
  org time, an out-of-credit banner while the latest call was refused for billing, and a warning when no API key is
  set; the default model, with the models the key can use to pick from. Admin page: English only, no localization
  keys. Linked from the admin nav as "LLMs".
- `POST /LLMs/DefaultModel` — sets the default model; audited as `LLMsDefaultModelChanged`.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Admin, Board | Read `/LLMs`. |
| Admin | Set the default model. |
| Any other human | Nothing. |

## Invariants

- Every streamed call writes one `llm_calls` row, after the stream ends or the caller stops reading, with the last
  token counts the provider reported. A failed log write is logged at Error and never breaks the caller's response.
- `ILLMsService.StreamAsync` never throws for a provider failure: the stream ends with a final event whose stop reason
  is `error` and whose `Failure` gives the short reason and whether it was out of credit. Caller cancellation still
  propagates.
- Out of credit logs an Error and turns the `anthropic-api-reachable` health check Unhealthy until a call succeeds.
  With no API key the check is Healthy and does not probe; otherwise it is a DNS probe of `api.anthropic.com`.
- Token counts and model lists (`CountTokensAsync`, `ListModelsAsync`) are not logged: they cost nothing.
- `llm-calls-prune` (Cron, daily 03:55 UTC) deletes calls started more than 90 days ago.
- No Anthropic SDK type crosses the section boundary: callers see `LLMRequest`, `LLMStreamEvent` and their records.

## Negative Access Rules

- No role but Admin and Board reaches `/LLMs`; Board cannot set the default model.

## Triggers

- A caller's `StreamAsync`; the daily prune.

## Cross-Section Dependencies

- Settings: reads and writes `LLMs:DefaultModel` through `ISettingsService`. Audit: `IAuditLogService`.
- Callers reference this section's `Contracts/`.

## Architecture

- `ILLMsService` (public, `Contracts/`): `StreamAsync`, `CountTokensAsync`, `ListModelsAsync`. A request may carry a
  JSON schema (`JsonOutputSchema`), and the model's answer then follows it (Anthropic structured output).
- `LLMsService` implements it and the internal `ILLMsCallLogService` (dashboard, out-of-credit read, prune); it is
  the only caller of `ILLMsRepository`, which owns `llm_calls`.
- `AnthropicClient` (internal, singleton, behind `IAnthropicClient`) is the only code that touches the Anthropic SDK.
  Config: `Anthropic:ApiKey` (`Anthropic__ApiKey`).

Stream usage and final events carry the resolved model id, including when the caller requests the default with `Model: null`. Token counts also accept a null model to use the configured default.
