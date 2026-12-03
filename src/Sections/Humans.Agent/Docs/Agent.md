<!-- freshness:triggers
  src/Sections/Humans.Agent/**
  src/Humans.Base/Services/GitHubCommunityFaqContentSource.cs
  src/Humans.Base/Configuration/CommunityFaqSettings.cs
  src/Sections/Humans.Backdoor/Controllers/BackdoorAgentController.cs
-->
<!-- freshness:flag-on-change
  Agent conversation/message/settings invariants, the preload corpus + the tool surface (fetch_section_doc / fetch_feature_spec / fetch_community_faq / handoff / get_audit_history), the Community FAQ (separate nobodies-collective/knowledge-base repo, cached in RAM, admin-reloadable), rate-limit/distress gating, and the admin status/reload/prompt-preview surface — review when agent services, stores, the tool catalog, the preload/Community FAQ readers, or the agent controllers change.
-->

# Agent — Section Invariants

Vocabulary: [`CONTEXT.md`](CONTEXT.md).

Conversational helper backed by Anthropic Claude. Available to any authenticated, active user when `AgentSettings.Enabled = true`.

Section-doc, feature-spec and Community FAQ readers log expected GitHub API/transport failures and independent timeouts at Warning without exception objects. Unexpected failures log at Error with their original exception. Null/empty fallbacks, explicit not-found handling, cache preservation and requested cancellation are unchanged.

## Concepts

- **Turn** — one question + one streamed assistant response (may include tool calls). A turn ends in an answer or in one of the outcomes in `AgentTurnOutcome`.
- **Preload corpus** — cacheable markdown prefix containing the section *index* (one line per section: key + tagline), help glossaries, access matrix, and route map. Section invariant bodies are NOT preloaded; the model fetches them on demand via the `fetch_section_doc` tool. Help glossaries are keyed by help-widget page, so the corpus regroups them under the `fetch_section_doc` key that covers each one — the model treats any heading it sees here as a tool argument.
- **One preload** — the index lists every key in `AgentSectionKeys.All`. Section bodies are fetched through tool calls, so the index is one tagline per section and stays far under Anthropic ITPM caps.

## Data Model

### AgentConversation

**Table:** `agent_conversations`

| Property | Type | Purpose |
|----------|------|---------|
| Id | Guid | PK |
| UserId | Guid | FK → User (cascade-delete) |
| Locale | string | User locale captured at conversation start |
| StartedAt | Instant | When the conversation started |
| LastMessageAt | Instant | Append timestamp of the most recent message |
| MessageCount | int | Cached number of messages in the conversation |

### AgentMessage

**Table:** `agent_messages`

| Property | Type | Purpose |
|----------|------|---------|
| Id | Guid | PK |
| ConversationId | Guid | FK → AgentConversation (cascade-delete) |
| Role | AgentRole | `User`, `Assistant`, `Tool` |
| Content | string | Message text or tool result |
| FetchedDocs | string[]? | Section/feature slugs the tool dispatcher loaded for this turn |
| Outcome | string? | Null for an answered turn; otherwise `limit_reached`, `distress_reply` or `failed` (`AgentTurnOutcome`). Rows written before the rename carry `rate_limited`, `self_harm_signal` or `error` until retention purges them. |
| HandedOffToFeedbackId | Guid? | Legacy. Was populated when `route_to_feedback` auto-created a Feedback report; Feedback and its tables are gone, so the id points at nothing. New turns leave it null. |
| PromptTokens / OutputTokens / CachedTokens | int | Anthropic usage; stored PromptTokens includes fresh input and cache writes, while CachedTokens counts cache reads |
| Model | string | Model id used for the turn |
| DurationMs | int | Wall-clock duration of the turn |
| CreatedAt | Instant | Append timestamp |

### AgentSettings

**Table:** `agent_settings`

Single-row table (PK `Id = 1`, enforced by `ck_agent_settings_singleton`) holding the live tunables: `Enabled`, `Model`, `DailyMessageCap`, `HourlyMessageCap`, `DailyTokenCap`, `RetentionDays`, `UpdatedAt`. Mutated only via `IAgentSettingsService`; reads served by the Singleton `IAgentSettingsStore` (warmup hosted service preloads it). Tool-call cap is `AnthropicOptions.MaxToolCallsPerTurn` (config, not DB).

### Rate-limit counters (in-memory)

Per-user message and token counters live in the Singleton `IAgentRateLimitStore`. Phase 1 has no persisted `agent_rate_limits` table — counters reset whenever the process restarts. Phase 2 revisits persistence if abuse traffic warrants it. Turns for the same user are serialized within the process, across request scopes: each waits before reading current settings, conversation history and quotas, and releases only after normal or failed/disconnected-turn usage is recorded. Waiting honours request cancellation and times out after five minutes; cancellation while waiting writes nothing. Different users can stream independently.

The member history page uses localized labels, including the link to each transcript, in all supported cultures.

## Actors & Roles

| Actor | Capability |
|---|---|
| Authenticated human | Send messages, read own history at `/Agent/Conversations`, drill into a single transcript at `/Agent/Conversation/{id}` (issue nobodies-collective/Humans#632 — own conversations only; cross-user → 404) |
| Admin | View operational status at `/Agent/Admin/Status` (usage / spend / unanswered turns / top docs / top users / Anthropic balance; the retention job's runs are on `/Cron`), configure settings at `/Settings#agent` (peterdrier/Humans#1634), view all conversations at `/Agent/Conversations` (Human column + filters, Older/Newer paging), drill into the diagnostic view at `/Agent/Conversations/{id}` (token counts, tool-call args, prompt preview), disable globally |
| Board | Everything Admin reads (status, all conversations, diagnostic view, prompt preview) and nothing Admin changes: `/Agent/Admin` is `BoardOrAdmin`, settings save and knowledge-base reload are `AdminOnly` |
| Anyone else (anonymous) | Widget not rendered; endpoints return 401 |

## Invariants

- The preloaded route map directs humans to `/Teams` for the team directory and `/Agent/Conversations` for assistant history; the shared FAQ uses the same team-directory route.

- The admin status view orders outcome buckets by count descending. The status service supplies bucket counts without display sorting; its top-ten document/user selectors and latency calculation remain ordered for selection and statistics.
- Top fetched documents combine case variants and resolve section-doc aliases to the canonical section before counting. The report applies this to existing transcript slugs without rewriting them; tool prefixes and handoff markers remain distinct.

- Enabled Anthropic DNS health probes propagate requested timeout/abort cancellation instead of reporting a DNS failure; disabled probes still skip DNS.

- FAQ overview routing summaries keep their 200-character prefix and word-boundary trimming without splitting UTF-16 surrogate pairs; complete source bodies are unchanged.
- Pricing directly selects the longest matching model-prefix key, ignoring case. An unknown model has no listed price; spend estimates retain their existing default rates.

Admin conversation-list paging clamps negative page numbers to zero and calculates offsets without integer overflow. A page beyond the available history stays empty rather than wrapping into earlier conversations; the Older link also stays within the integer page range.

Conversation list and transcript GETs propagate request cancellation through viewer resolution before their conversation reads; ownership denials remain 404. Prompt-preview token counting also propagates request cancellation without a failure warning; vendor failures still render the preview without a token count.

The per-turn context reports `UserInfo.State` as `AccountState`, with `Unknown` when the account cannot be resolved. Consent Admin review is an independent annotation and never becomes an admission or access flag. The context is rendered as text, not persisted.

1. **Terms link, not gate.** The Assistant panel shows a persistent "AI Terms" link below the composer that opens `/Legal/agent-chat` (the rendered Agent Chat Terms from `nobodies-collective/legal`). There is no explicit consent step — opening the panel and sending a message constitutes use; the terms describe what's sent, retention, and rights. The team-required-doc consent flow (`IConsentService.GetPendingDocumentNamesAsync`) is intentionally NOT used here; agent use is opt-in, not a membership precondition.
<!-- NOTE: Data sent to Anthropic per turn: display name, preferred locale, tier, account state, role assignments (names + expiry), team memberships (names only), consent pending list, open ticket IDs, open shift IDs, and conversation messages. Data NOT sent: email, phone, birthday, dietary/medical fields, payment info, profile picture, other users' personal data. Anthropic DPA: 30-day retention for abuse monitoring, no training on API inputs. GDPR export (IUserDataContributor) and retention purge (AgentConversationRetentionJob) cover the full lifecycle. -->
<!-- NOTE: Prototype validated both models on 20 curated questions (onboarding, membership tiers, teams, roles, legal/consent, tickets, shifts, governance, camps, edge cases, off-topic refusal). Graceful degradation (section not preloaded, dynamic-fetch tool not yet wired) produces 'I don't have information about that' + handoff offer — never a confident-wrong answer. All URLs spot-checked against real controllers were real. Locale (Spanish/Catalan) correct from both models. No category-level failures across 20 questions. -->
2. **Enabled gate.** If `AgentSettings.Enabled = false`, the widget is hidden and the `POST /Agent/Ask` preflight returns `503 ServiceUnavailable`. A turn disabled while waiting returns the stream’s `disabled` finalizer.
3. **Rate limit.** Per-user daily and hourly caps from `AgentSettings`. A preflight quota hit returns `429 TooManyRequests`; a quota exhausted while waiting for another turn returns the stream’s `limit_reached` finalizer. Neither calls the provider. A null, empty or whitespace-only message, or one over `AgentAskRequest.MaxMessageLength` (4000 chars; the widget’s `maxlength` is client-only), returns `400` after viewer resolution and before quota checks, transcript writes or provider work. Nonblank message content is preserved.
4. **Tool whitelist.** Only `fetch_feature_spec`, `fetch_section_doc`, `fetch_community_faq`, `handoff`, `get_audit_history`, `get_shift_details` are valid tool names (`AgentToolNames.All`). Unknown names return a tool error. `fetch_section_doc` is restricted to a whitelisted set of section keys; `fetch_feature_spec` accepts only filename-safe stems (letters, digits, `-`, `_`). Both fetch from `nobodies-collective/Humans@main` via `IGuideContentSource` and cannot read arbitrary paths. `fetch_section_doc` reads `src/Sections/Humans.{key}/Docs/{key}.md`, since a section's invariants doc lives inside its own project (`AgentSectionDocReader.SectionProjectFolder`). `fetch_community_faq` resolves against topics listed by a separate `IGuideContentSource` instance (`GitHubCommunityFaqContentSource`) bound to the `nobodies-collective/knowledge-base` repo instead. Both GitHub sources reuse Base’s internal `GitHubMarkdownReader` for file/folder/tree reads and cancellation, while retaining separate settings, credentials and product headers. Truncated recursive listings warn and remain incomplete.
5. **Tool loop bound.** At most `AnthropicOptions.MaxToolCallsPerTurn` (default 3) tool calls per turn, enforced server-side. Once the cap is exceeded mid-loop, further `tool_use` blocks in that turn get an error result telling the model to answer now instead of looking up more; the next model call then withholds tool use entirely (`ToolChoice: none`) so the model must synthesize a final answer from the results already gathered rather than the turn dead-ending on interim text (nobodies-collective/Humans#1107). Each tool-use response is replayed to the next call block for block, thinking and redacted-thinking blocks included and in their original order, because models that think (Claude 5) reject a tool-use turn that comes back without them; only empty text blocks are dropped and unparseable tool arguments become `{}`.
6. **Outcome logging.** Every turn that does not end in an answer writes an `AgentMessage` with `Outcome != null`.
   <!-- wheat: docs/superpowers/specs/2026-07-30-faq-proposals-production.md §How this run differed -->
   `Outcome` is written only for limit-reached, distress-reply and failed turns. An answer that fails to help ("I don't know") is an ordinary assistant message, so unanswered counts are not a knowledge-gap signal; FAQ triage reads transcripts.
   Distress, limit and silent-turn replies come from Agent resources in the member/conversation locale
   (all supported cultures, English fallback). Stored handoff text reuses the widget’s
   `Agent_HandoffDrafted` key so the live reply and transcript cannot drift.
   The issue widget displays localized server upload refusals from JSON error responses, falling back to its localized validation message for other response shapes.
   The widget’s browser error/status messages and Close label are localized too; its
   rendered data attributes supply its fallback messages, including the handoff fallback.
   Interrupted streams retain partial answers and issue handoffs with a localized error
   note. EOF without a finalizer is an interruption; a received finalizer protects the
   completed reply from subsequent transport failures. Provider EOF without a finalizer
   also ends the turn with an error, preserving partial prose and usage from completed
   requests. Both provider error finalizers and missing-finalizer interruptions mark that
   same assistant row with `Outcome = "failed"`, so the admin unanswered filters include it
   without adding a second failure row. Stop reasons are scoped to each provider request; incomplete requests never
   dispatch their pending tools using a previous request's stop reason.
7. **Append-only conversations per user.** A user can only post to conversations they own. `AgentService.AskAsync` checks ownership before anything else, and `AgentController.Ask` answers a foreign conversation id with 403 before the stream opens. Reading someone else's transcript at `/Agent/Conversation/{id}` stays 404, so a read never confirms the id exists.
8. **A handoff is a draft only.** `handoff` carries `{title, category, description}`. The dispatcher never writes a row server-side; the SSE stream emits a `handoff` event and the client opens the Issues submission modal pre-filled. The user reviews and submits via `POST /Issues`.
   Unrecognized categories, including undefined numeric enum values, fall back to Question.
<!-- a handoff is a draft only; do not revert to server-side auto-creation of Issue rows. -->
9. **Retention.** Conversations older than `AgentSettings.RetentionDays` are hard-deleted daily.
10. **Single provider.** One `AnthropicClient` instance, one configured model at a time. No multi-provider fallback in Phase 1. Spend estimates use each message’s recorded model: the Claude 5 family, Haiku 4.5 and Opus 4.5–4.8 use their published rates, while legacy Opus 4/4.1 retain their higher rates. Unknown models use the Sonnet fallback. Cache writes join fresh input in stored totals and daily-token accounting, including interrupted turns; stream finalizers retain the provider’s separate counters. A provider stream that reaches EOF without its terminal event emits an error finalizer with its known input, output and cache usage rather than falling through to zero-usage accounting. Completed streams emit only one finalizer. The adapter also supplies internal, non-serialized usage snapshots at message start and cumulative usage updates. Input-token updates replace the initial count when supplied; later deltas that omit it retain the last reported count, including in EOF error finalizers; the turn accumulates only changes within each provider request. Cancellation or disposal before a terminal frame therefore bills the usage already reported, without inventing unreported output or adding the same counters again at completion. The spend estimate prices writes at the standard input rate, without their premium. Historical rows that omitted writes remain unchanged.
11. **A turn never ends with an empty assistant reply.** If the tool loop (including cap-hit synthesis) produces no assistant prose, `AgentService` fills in a localized fallback before persisting instead of storing/streaming a blank bubble: for a handoff, it persists the widget's own `Agent_HandoffDrafted` resource string (persisted only, not streamed — the widget already renders its own localized line live); otherwise a generic "couldn't answer" fallback that IS streamed to the client and logged as a warning (nobodies-collective/Humans#1144).
12. **A doc-fetch miss is recoverable, never a dead end.** `fetch_section_doc` / `fetch_feature_spec` / `fetch_community_faq` name the accepted keys in their error string so the model can correct its own call. `AgentSectionKeys` (`Humans.Agent.Contracts`) owns the accepted key set and additionally resolves the help-widget key namespace onto section keys (`Profile`/`Profiles`→`Users`, `ConsentReview`→`Consent`, `LegalAndConsent`→`Consent`, `Admin`/`Board`→`Governance`, `Barrios`→`Camps`, `CityPlanning*`→`CityPlanning`, `ContainerMap`→`Containers`); every alias target must be whitelisted, and every glossary heading the preload corpus emits must resolve.
<!-- NOTE: Model default is Sonnet 4.6 (not Haiku). Prototype validated that Haiku is ~3x cheaper (~$7/mo vs ~$20/mo at 5 sessions/day x 4 turns) but Sonnet's precision and grounding matter for a support helper — both are production-viable but Sonnet is more concise and confidently grounded. The model is admin-configurable at AgentSettings.Model so the org can revisit after real usage data. -->

13. **A `max_tokens` cutoff mid tool-call JSON continues the tool loop, not a dead end.** `AnthropicClient` closes the current content block on truncation regardless of stop reason, so `AgentService` treats `stop_reason == "max_tokens"` the same as `"tool_use"` for loop continuation (nobodies-collective/Humans#963). Truncated/unparseable tool-call arguments are swapped for `{}` before the call is replayed to the provider (`ReplayableToolCalls`) — the API rejects an unmatched `tool_use` block otherwise — while the dispatcher still sees and reports the original malformed payload for the current call. Non-object roots and incorrectly typed string arguments also return a recoverable tool error before any lookup or issue-proposal confirmation. Missing/null strings retain their existing empty-value behavior. Malformed arguments are logged at Warning with their reason, without exception stacks; Only argument parsing and validation are classified as malformed arguments; dependency failures, including `JsonException`, propagate to the turn’s Error handler.
14. **Interrupted turns attempt an error trace and always account for known usage.** `AskAsync` drives the turn’s async enumerator manually so exceptions and early disposal both enter cleanup. Unless a normal assistant reply was saved, cleanup attempts an uncancelled assistant message with `Outcome = "failed"` and the accumulated provider usage (nobodies-collective/Humans#963, nobodies-collective/Humans#990). Turn accounting runs once in the outer cleanup path before releasing the per-user lock, even if saving the normal reply or error trace fails. Transcript persistence failures still propagate; they cannot turn provider usage into a free retry or bypass daily/hourly caps.

## Negative Access Rules

- Non-authenticated users never see the widget and always receive 401/403 from endpoints.
- A Board member **cannot** change agent settings or reload the Community FAQ; the reload form is hidden behind `authorize-policy="AdminOnly"` and the POSTs refuse.
- Withdrawal of use: there is no in-app revoke button; users who want their conversation history deleted contact the Board via the email in the Terms.
- A purged conversation (retention job, or GDPR erasure of the user) is gone from member, admin, and Backdoor views alike — there is no archive.

## Tooling API — `/api/backdoor/agent`

Read-only HTTP surface for QA/prod chat-history review by dev tooling and a dev-side Claude (issue nobodies-collective/Humans#631). The controller lives in `Humans.Backdoor` and reads this section through `Humans.Agent.Contracts.IAgentTranscriptRead`; the section keeps the data and the contract, not the endpoint. One `X-Api-Key` gate for the whole Backdoor API, resolved to the human who owns the key. `AgentConversationTranscriptSnapshot` owns the unanswered and handoff counts; summary and detail responses consume those same computed properties.

| Endpoint | Purpose |
|----------|---------|
| `GET /api/backdoor/agent/conversations?unansweredOnly&handoffsOnly&userId&take&skip` | Conversation summaries. `take` clamped 1–200 (default 50). Each row includes `UnansweredCount` (messages with `Outcome`), `HandoffCount` (legacy `HandedOffToFeedbackId` links plus `handoff` invocations recorded in `FetchedDocs`), `LastUserMessagePreview` (200 UTF-16 code-unit cap, preserving Unicode surrogate pairs), `UserDisplayName` resolved via `IUserService.GetUserInfosAsync`. |
| `GET /api/backdoor/agent/conversations/{id}` | Full conversation envelope + ordered messages (Role, Content, CreatedAt, Model, Outcome, HandedOffToFeedbackId, FetchedDocs). |
| `GET /api/backdoor/agent/conversations/{id}/messages` | Messages-only view (same per-message shape). |

Missing, unknown or revoked key → 401. Unknown id → 404. Mutations (deletion, settings) stay on the admin web UI. Anything purged by `AgentConversationRetentionJob` is gone from this API too — there is no separate archive.

## Triggers

- `AgentConversationRetentionJob` stays internal to the section; registration uses its runtime type through `ISectionJobs`, and Cron runs it.

- On `handoff` tool call: no server-side write. `AgentService` yields an `AgentHandoff` token; the client opens the Issues modal pre-filled. Handoff titles and descriptions retain the form's 200/5000 UTF-16 code-unit limits without splitting a Unicode surrogate pair. The user submits (or doesn't) via `POST /Issues` — admin triage filtering hooks into the Issues section, not Agent.
- Admin settings saves require a resolved actor and record `AgentSettingsUpdated` after persistence and store refresh, including the selected settings values. The singleton uses `EntityType = "AgentSettings"`, `EntityId = Guid.Empty`, with its numeric id in the description. The model name is required and limited to the database’s 64 characters; invalid forms show their validation errors before writing. The form offers the models Anthropic's Models API lists for the configured key (all pages fetched on each render with a 5-second limit, newest first; pagination failure or cancellation never returns a partial list) with each one's price from `AgentPricing`, and always includes the saved model; if the list call fails, the saved model is the only option and the form says so.
- All seven settings fields must be posted explicitly. Missing fields redisplay validation errors before updating the singleton; omitting retention cannot set it to zero and purge existing conversations. Explicit false and zero remain accepted.
- On `AgentSettings` update: `IAgentSettingsStore` reloads the singleton; next request sees the new value. Requests and token counts use this stored model; there is no configuration fallback model.
- The admin status report computes its balance-unavailable reason from `AnthropicOptions.AdminApiKey`. It makes no balance API call; the card links to the Anthropic Console.
- On user deletion: no cross-section cascade. Agent owns no FK to `users`; orphaned `agent_conversations` rows are cleaned up by `AgentConversationRetentionJob` within `RetentionDays`.

## Cross-Section Dependencies

- **Audit actions:** declared on `AgentAuditActions` (`src/Sections/Humans.Agent/AgentAuditActions.cs`), one `AuditActionDefinition` each, written through `IAuditLogService`: `AgentSettingsUpdated`.
- **Issues** — a handoff is a client-side issue draft (title/category/description) that pre-fills the Issues modal (`POST /Issues`). The agent does not write Issue rows itself.
- **Consent (Legal)** — the Consent section's `LegalDocumentService` resolves the `agent-chat` slug to the `AgentChat/` folder in the legal repo and renders content at `/Legal/agent-chat`. The Assistant panel links there from the composer footer — a URL-only dependency; Agent injects nothing from Consent for it.
- **Users / Auth / Teams / Governance / Consent / Tickets / Shifts** — `IAgentUserContextProvider` composes the per-turn user context from `IUserService.GetUserInfoAsync`, `ISystemRoleService.GetActiveForUserAsync` (`AgentPromptAssembler` orders role names with the ordinal comparer when rendering context), `ITeamService.GetUserTeamMembershipsAsync` (`IsProfileMembership` selects active non-Volunteers teams and retains hidden flags), `IGovernanceService.GetMembershipTierAsync` (tier), `IConsentService.GetPendingDocumentNamesAsync` (surfaces pending docs in snapshot — not a gate; `AgentPromptAssembler` orders their names with the ordinal comparer when rendering context), `ITicketService.GetUserTicketHoldingsAsync` (`OpenTicketOrderIds`), `IShiftView.GetUserAsync`, and `ISettingsService.GetActiveEventSettings`. Signup blocks carry their minimum/maximum dates, distinct-day count and earliest active-day status, independent of source order.
- **Base (inward, publishing)** — `ISectionAnnotations` (`ISectionAnnotations`) publishes one "Agent doc key" annotation per `AgentSectionKeys.All` canonical key into `ISectionCatalog`, so `/Debug/Sections` shows where the assistant answers from a first-party doc and where it falls back to the community FAQ (nobodies-collective/Humans#1509). Canonical keys only, not aliases: an alias is a spelling the model uses, not a section with a doc. The key set stays a deliberate subset — operator-only sections are off it — and the catalog checks it, never derives it. A `SectionCatalogTests` case pins that every canonical key names a real section.
- **GDPR** — `AgentService` implements `IUserDataContributor` so per-user export pulls conversation history across the resolved `AllUserIds`, including archived merge sources, ordered by conversation start. Transcripts remain keyed to their original owner; unrelated conversations remain excluded. Conversation start/last-message and message creation dates serialize as UTC ISO 8601 strings. User deletion hard-deletes conversations and cascades to their messages; the retention job also purges old conversations.

## Architecture

`AgentService` owns stored history lists, member/admin transcript projections, the ownership-checked member conversation view, admin prompt-preview reconstruction and merge-chain GDPR export. Prompt previews keep replay rules aligned with turns, propagate cancellation and tolerate vendor token-count failures. Ownership mismatch still returns null; transcript shapes, export ordering, user-context tail generation and cancellation are unchanged. No DI registration or public contract is added.

**Owning services:** `AgentService`, `AgentSettingsService`, `AgentToolDispatcher`, `AgentUserContextProvider`, `AgentDistressCheck`, `AgentPromptAssembler`, `AgentPreloadCorpusBuilder`, `AgentPreloadAugmentor`, `AnthropicClient`. `AgentPreloadAugmentor` collects each section's `ISectionHelp` glossary contribution (only `SectionHelpContent.Faq` still lives in `Humans.Base`) and implements internal `IAgentPreloadAugmentor` beside it in `Services/Preload/`; `AgentConversationRetentionJob` lives under `Jobs/` and calls internal `IAgentService`, its registration and schedule contributed via `Section.cs`.
**Owned tables:** `agent_conversations`, `agent_messages`, `agent_settings`.
**Status:** the section lives in its own project, `src/Sections/Humans.Agent`, with its cross-section surface in the project's own `Contracts/` folder. Everything except `Section`, `AgentResource`, the generated migrations, and the `Contracts/` types (`AgentSectionKeys`, `AgentRole`, `IAgentTranscriptRead` + its snapshot records) is `internal`, enforced at build time by HUM0034. Retention wiring: `tests/Humans.Agent.Tests/AgentArchitectureTests.cs`; page rendering: `tests/Humans.Integration.Tests/Controllers/AgentPageRenderTests.cs`. Retention stays on internal `IAgentService`; widget and health probes read `IAgentSettingsService.Current.Enabled`. The internal preload augmentor stays beside its implementation. These paths reuse the existing scoped services and singleton preload registration; no separate public availability or retention alias remains. **No cross-section FK or nav at the EF level** — `agent_conversations.UserId` and `agent_messages.HandedOffToFeedbackId` are bare Guid columns.

- **DI registration** lives in `Section.Register` at the project root, discovered by Shell through `ISection`. Nothing in `Humans.Web` names the section.
- **Stores** — `IAgentSettingsStore` and `IAgentRateLimitStore` are Singleton (in-process), section-internal. `AgentSettingsStoreWarmupHostedService` populates the settings store at startup. A settings warmup failure logs a warning and lets the app boot with disabled defaults; saving settings repopulates the store. Requested startup cancellation propagates. `AgentPreloadWarmupHostedService` warms the GitHub-backed preload caches after startup. Its read-only warmup honours host shutdown cancellation; shutdown is logged as cancellation rather than a fetch failure. Both are registered by `Section.Register`.
- Only complete FAQ indexes and preload corpora are held for the process lifetime. Transient listing/document/section failures may return degraded content for the current call, but the next call retries missing content. A FAQ reload stages every document before publishing and preserves the previous bodies, index and preload corpus on any fetch failure. The admin reload action reports a failed refresh instead of claiming success. Reads/builds started before a successful reload may finish for their callers but cannot overwrite the refreshed document, topic index or preload corpus caches.
- Ask forwards request cancellation through its initial viewer lookup before turn setup, as well as through the streamed turn. Cancellation during that lookup propagates before provider work starts.
- GitHub-backed section, feature and community readers propagate caller cancellation. A cancelled fetch/list/reload is never converted to a missing document or published as an incomplete topic index; an existing index remains usable.
- **Repositories** — `IAgentRepository` (Scoped) is the single repository for the section: settings (`agent_settings`), conversations (`agent_conversations`), and messages (`agent_messages`). Nothing in the section injects `HumansDbContext` directly; `AgentRepository` injects `AgentDbContext` instead.
- **DbContext** — `AgentDbContext` (`Data/AgentDbContext.cs`, internal sealed) is the section's own per-section EF model (nobodies-collective/Humans#858 split): maps only `agent_conversations`, `agent_messages`, `agent_settings`, with its own `__EFMigrationsHistory_Agent` table and migrations under `Data/Migrations/`. Same database and connection as `HumansDbContext` — the split is a code-side partition of the EF model, not a separate database.
- Optional token-count and model-list reads normalize SDK API/I/O failures into standard HTTP/I/O exceptions at the adapter boundary. Their services retain their fallbacks, logging expected dependency failures at Warning without stacks and unexpected failures at Error with the original exception. Caller cancellation propagates.
- Handled Anthropic streaming API, SSE and transport failures log a Warning with their reason and no exception stack, then emit the existing error finalizer. Unexpected failures retain Error diagnostics; caller cancellation propagates.
- **Provider boundary** — `IAnthropicClient` (Singleton, wraps the `Anthropic` 13.10.0 SDK) is the only place that touches the Anthropic API. `AgentService` knows nothing about HTTP, retries, or SDK-specific types.
- **Tooling** — `IAgentToolDispatcher` is the only path that loads section/feature markdown. `handoff` does NOT call any service from the dispatcher — it returns a marker that `AgentService` rehydrates from the tool args (parsed in `ParseHandoffArgs`) and emits as an `AgentHandoff` SSE frame. The whitelist of tools is enforced in dispatcher constants; unknown names short-circuit before any I/O.
- **Authorization** — `AgentController.Ask` performs the enabled gate inline (returning 503 if disabled), then calls `IAuthorizationService.AuthorizeAsync(User, userId, [new AgentRateLimitRequirement()])` which runs `AgentRateLimitHandler` (resource-based; both types are section-internal, so there is no named policy in Shell) — the handler only checks per-user daily message cap, daily token cap, and hourly message cap. A failed authorization yields `429 TooManyRequests`. Widget visibility is controlled by `AgentSettings.Enabled`; there is no role check and no consent gate.

### Touch-and-clean guidance

- Do **not** call the Anthropic SDK directly outside `AnthropicClient`.
- Do **not** fetch `docs/features/global/` or `src/Sections/Humans.<Section>/Docs/` markdown outside `AgentSectionDocReader` / `AgentFeatureSpecReader`; both route through the shared `IGuideContentSource` (Octokit, cached) and enforce the whitelist + filename-safe-stem validation. `AgentFeatureSpecReader` derives its servable set from the repository tree — every section `Docs/features/*.md`, plus `docs/features/global/` — so a new spec needs no registration. Feature stems resolve case-insensitively but fetch the indexed filename spelling; accepted case variants share one cached body.
- Do **not** add new tool names without updating both `AgentToolNames` and `IAgentToolDispatcher` whitelist; an unknown name must be a hard error, never a fallthrough.
- Do **not** make `handoff` write rows server-side. A handoff is a draft; the user submits.
