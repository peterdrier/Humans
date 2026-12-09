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
- The **model catalog** (`Services/LLMModelCatalog.cs`) is a list kept in code: per model its id, **family** (fable,
  mythos, opus, sonnet, haiku), display name, valid **effort levels** (`low` to `max`; the effort the model reasons at),
  default effort, per-1M-token prices (input, output, cache read) and a tier note. Exactly one model per family is
  marked **current**. Anthropic publishes no catalog or pricing API, so a new model or price is a code change (the weekly
  dependency job proposes it): add the row and move `Current` to it. The file names its sources and as-of date. A model
  with no effort levels is priced for call history only. Spend estimates elsewhere price a call through
  `ILLMsService.GetPrice`; a dated snapshot id is priced as its model, and an unknown model as Sonnet 4.6.
- The **default** is a family plus an effort level: the `LLMs:DefaultModel` setting holds the family and
  `LLMs:DefaultEffort` the effort, both set on `/LLMs`. It resolves at call time to the family's current model, so the
  default rolls forward when the catalog's current model does, with no admin action. A model id saved before defaults
  were families is read as that model's family. When the current model does not accept the picked effort, calls use the
  nearest level it accepts (the lower one on a tie) and `/LLMs` says so. A request with a null `Model` gets the
  resolved model and effort. A request naming the resolved model and no effort also gets that effort (the Agent pins
  the model it was given across a turn); any other named model gets no effort unless the request names one. Unset, or
  when the saved value names no family or effort in the catalog, the default is the sonnet family at the model's default
  effort and `/LLMs` warns. A default saved without an effort takes the current model's default effort. The Agent uses
  this default.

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
  set; the default family and effort, picked from the catalog's families, with the model it resolves to today, and a
  warning when the saved default is not in the catalog or its effort was clamped. Admin page: English only, no localization keys. Linked from the admin nav as "LLMs".
- `POST /LLMs/DefaultModel` — sets the default family and effort (`choice` = `family|effort`); a family or effort the
  family's current model does not accept is refused and nothing is saved. Audited as `LLMsDefaultModelChanged`, with the
  old and new family and effort.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Admin, Board | Read `/LLMs`. |
| Admin | Set the default family and effort. |
| Any other human | Nothing. |

## Invariants

- Every streamed call writes one `llm_calls` row, after the stream ends or the caller stops reading, with the last
  token counts the provider reported. A failed log write is logged at Error and never breaks the caller's response.
- `ILLMsService.StreamAsync` never throws for a provider failure: the stream ends with a final event whose stop reason
  is `error` and whose `Failure` gives the short reason and whether it was out of credit. Caller cancellation still
  propagates.
- Out of credit logs an Error and turns the `anthropic-api-reachable` health check Unhealthy until a call succeeds.
  With no API key the check is Healthy and does not probe; otherwise it is a DNS probe of `api.anthropic.com`.
- Token counts are not logged: they cost nothing.
- `llm-calls-prune` (Cron, daily 03:55 UTC) deletes calls started more than 90 days ago.
- No Anthropic SDK type crosses the section boundary: callers see `LLMRequest`, `LLMStreamEvent` and their records.

## Negative Access Rules

- No role but Admin and Board reaches `/LLMs`; Board cannot set the default family or effort.

## Triggers

- A caller's `StreamAsync`; the daily prune.

## Cross-Section Dependencies

- Settings: reads and writes `LLMs:DefaultModel` and `LLMs:DefaultEffort` through `ISettingsService`. Audit: `IAuditLogService`.
- Callers reference this section's `Contracts/`.

## Architecture

- `ILLMsService` (public, `Contracts/`): `StreamAsync`, `CountTokensAsync`, `GetPrice`. A request may carry a
  JSON schema (`JsonOutputSchema`), and the model's answer then follows it (Anthropic structured output), and an
  `Effort`, sent as `output_config.effort` only to a model whose catalog row lists that level; otherwise it is dropped.
- `LLMsService` implements it and the internal `ILLMsCallLogService` (dashboard, out-of-credit read, prune); it is
  the only caller of `ILLMsRepository`, which owns `llm_calls`.
- `AnthropicClient` (internal, singleton, behind `IAnthropicClient`) is the only code that touches the Anthropic SDK.
  Config: `Anthropic:ApiKey` (`Anthropic__ApiKey`).

Stream usage and final events carry the resolved model id, including when the caller requests the default with `Model: null`. Token counts also accept a null model to use the configured default.
