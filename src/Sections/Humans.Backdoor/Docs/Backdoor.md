<!-- freshness:triggers
  src/Sections/Humans.Backdoor/**
  src/Humans.Web/Authorization/MembershipRequiredFilter.cs
  src/Humans.Web/Authorization/NameRequiredFilter.cs
  src/Sections/Humans.Agent/Contracts/IAgentTranscriptRead.cs
  src/Sections/Humans.Issues/Contracts/IIssueTriage.cs
  src/Sections/Humans.Notifications.Contracts/INotificationInboxRead.cs
  src/Sections/Humans.Surveys/Contracts/ISurveyAnalysisRead.cs
  src/Sections/Humans.Store/Contracts/IStoreAccountingRead.cs
  src/Sections/Humans.Expenses/Contracts/IExpenseReportService.cs
  src/Sections/Humans.Tasks/Contracts/ITaskWrite.cs
  src/Sections/Humans.Finance.Contracts/IFinanceService.cs
  src/Sections/Humans.Holded/Contracts/IHoldedService.cs
  src/Sections/Humans.Budget/Contracts/IBudgetService.cs
  src/Sections/Humans.Permissions/Contracts/IPermissionService.cs
  src/Sections/Humans.Teams.Contracts/ITeamService.cs
  src/Sections/Humans.Store/Contracts/StoreRoles.cs
-->
<!-- freshness:flag-on-change
  Re-read the surface table and the auth model whenever a controller, the key service or the auth filter changes: the routes are a published contract for agents, and the "one key = one human" rule is the whole point of the section.
-->

# Backdoor — Section Invariants

Vocabulary: [`CONTEXT.md`](CONTEXT.md).

The Backdoor API. Every key-authed API an agent talks to lives here, under `/api/backdoor/*`, gated by one personal key per human.

## Concepts

- A **Backdoor API key** is a key created for a *person*, not a service. Its plaintext exists only at the moment of creation; the database keeps a SHA-256 hash and a 12-character display prefix.
- **Create / rotate / revoke** are the whole lifecycle. There is no "read the key back" — a lost key is rotated.
- A **scope** (`BackdoorScope`) names who a key-authed controller serves. Every controller declares one with `[BackdoorScope(...)]`. A person may hold a key when any scope other than Member admits their active account, and the key reaches only the controllers whose scope admits them. There are three: **Member** (`Member`: any active member who has filled in the names the site asks for before any page, the same two gates every page applies), which no controller declares and which lets every such member connect to `/mcp` through "Sign in with Humans" and see the tools meant for any member, but never hold a key (Peter, 2026-12-02: keys may go away in favour of MCP); **Admin and Board** (`AdminAndBoard`: a full Admin or a Board member), declared by every controller except tasks; and **Tasks** (holds `Tasks.Manage` on some team, through `IPermissionService`; TasksAdmin and Admin hold it everywhere), declared by the tasks bulk-load controller. A new scope is an enum value plus its test in `BackdoorApiKeyService.AdmitsAsync`.
- A **connection** is one person's "Sign in with Humans" approval for one app (Claude, Claude Code, Codex, VS Code or any other that identifies itself by a metadata address): the OAuth authorization behind their tokens. Like a key it acts as that person; unlike a key it is made by pressing Allow, not created on the keys page.
- The **Backdoor API** is the key-authed APIs Backdoor owns. Each is a thin orchestrator over another section's public contracts interface; Backdoor owns no domain data beyond its keys.

## Data Model

### BackdoorApiKey

**Table:** `backdoor_api_keys`

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| UserId | Guid | The human the key belongs to; every request authenticates as them |
| KeyHash | string(64) | SHA-256 of the plaintext, lowercase hex. Unique |
| DisplayPrefix | string(16) | First 12 characters of the plaintext, so a human can tell their rows apart |
| Label | string(100) | Free text — what the key is for |
| CreatedAt | Instant | |
| CreatedByUserId | Guid? | Who made it (the owner, or an Admin creating it for them); nulled on their erasure |
| LastUsedAt | Instant? | Stamped on every successful resolve |
| ExpiresAt | Instant? | Null for Admin and Board owners; otherwise 30 days after creation or rotation. A null key lapses at `CreatedAt` + 30 days once its owner is no longer Admin or Board |
| RevokedAt | Instant? | Null means active |
| RevokedByUserId | Guid? | |

**Indexes / constraints:** unique on `KeyHash` (a presented key must resolve to at most one row); non-unique on `UserId`.

**Cross-section FKs:** `UserId`, `CreatedByUserId`, `RevokedByUserId` → `Users.User` (Users), as bare Guids — the Identity tables stay in `UsersDbContext`.

### BackdoorOAuthConnection

**Table:** `backdoor_oauth_connections`. OpenIddict's authorization, stored through `BackdoorOAuthConnectionStore` over `IBackdoorOAuthRepository`.

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| UserId | Guid | The person who pressed Allow (OpenIddict's subject) |
| ClientId | string(100) | The OAuth client: the app's metadata address (such as `https://claude.ai/oauth/mcp-oauth-client-metadata`), or `humans-claude` for connections made before Claude sent its own |
| Status | string(50) | `valid` or `revoked` |
| Type | string(50) | `permanent` for an approval; `ad-hoc` for OpenIddict's own |
| Scopes | string(500) | Space-separated; only `offline_access` is granted |
| CreatedAt | Instant | |
| Properties | string? | OpenIddict's extra properties, JSON |

**Indexes:** non-unique on `UserId`.

### BackdoorOAuthToken

**Table:** `backdoor_oauth_tokens`. OpenIddict's token entries (authorization codes, access and refresh tokens), stored through `BackdoorOAuthTokenStore`.

| Property | Type | Notes |
|----------|------|-------|
| Id | Guid | PK |
| ConnectionId | Guid? | FK to `backdoor_oauth_connections`, cascade delete |
| ClientId | string? | |
| UserId | Guid? | Subject |
| Type | string | OpenIddict token type |
| Status | string | `valid`, `inactive`, `redeemed`, `rejected` or `revoked` |
| CreatedAt / ExpiresAt / RedeemedAt | Instant? | |
| ReferenceId | string? | Unique; set for reference tokens |
| Payload | string? | The protected token, for reference tokens |
| Properties | string? | JSON |

**Indexes:** unique on `ReferenceId`; non-unique on `UserId`. Neither table carries a concurrency token. OAuth clients are not stored: they come from code (`BackdoorOAuthClients`).

**Cross-section FKs:** `UserId` on both → `Users.User`, as a bare Guid.

## Routing

| Route | Access | Serves |
|-------|--------|--------|
| `/api/backdoor/logs` | read | The in-memory log ring (`InMemoryLogSink`, Base) |
| `/api/backdoor/agent/conversations` | read | Agent conversation transcripts — list, one conversation, its messages; list previews directly select the newest nonempty user message (first on equal timestamps) and retain a 200 UTF-16 code-unit cap without splitting Unicode surrogate pairs — via `IAgentTranscriptRead` |
| `/api/backdoor/issues` | read + write | The issue queue, via `IIssueTriage`; `GET /{id}/screenshot` streams the screenshot (the payload's `ScreenshotUrl`) behind the same reach check |
| `/api/backdoor/surveys` | read | Survey definitions, responses and aggregates, via `ISurveyAnalysisRead` |
| `/api/backdoor/store/order-lines?year=` | read | One row per Store order line of the year — camp and team orders — with effective price, stored snapshot price, VAT, revenue account and invoice number, via `IStoreAccountingRead` |
| `/api/backdoor/store/order-history?year=` | read | One row per audit entry about a Store order of the year (lines added/removed, payments, refunds, deposit returns, invoice, catalog price changes to its products), with actor and description, via `IStoreAccountingRead`; each call is audited (`StoreOrderHistoryExported`) against the key owner, and refused (403) unless the owner can administer the Store (Admin, StoreAdmin, FinanceAdmin) |
| `/api/backdoor/store/payments?year=` | read | One row per `Paid` Store payment of the year (refunds negative) with its Stripe payment intent id, via `IStoreAccountingRead` |
| `/api/backdoor/finance/expense-reports?year=&status=` | read | The key owner's expense-report review queue — everything `/Expenses/Review` would show them, filterable by budget year and status — via `IExpenseReportService.GetReviewQueueAsync` |
| `/api/backdoor/finance/expense-reports/{id}` | read | One report in full, including its lines, gated by the same `View` check `/Expenses` uses. One rule, as on `/Expenses/{id}` (peterdrier/Humans#2834): whoever may view the report gets all of it: payee name, masked IBAN and the whole payment state (`registeredInHolded`, `owedToMember`, `memberRegisteredTotal`, other amount, paid, paid on, total paid). The raw IBAN never leaves. The push half and the Holded contact/supplier-account/doc ids are finance-admin tooling and go to a finance admin only |
| `/api/backdoor/finance/expense-reports/{id}/attachments/{attachmentId}` | read | The stored bytes of one attachment, same `View` gate as the owning report |
| `/api/backdoor/finance/creditor-accounts` | read | Every 400000xx creditor account, its bindings (all of them) and the bindings with no account at all, via `IFinanceService.ListCreditorAccountsAsync` |
| `/api/backdoor/finance/creditor-accounts/{num}/ledger` | read | One account's balance and cached journal lines, contact header included, via `GetCreditorLedgerAsync` |
| `/api/backdoor/finance/category-map` | read | Every live `finance_holded_category_maps` row, via `GetCategoryMapAsync` |
| `/api/backdoor/finance/sepa-transfers` | read | Every generated SEPA transfer with its booking state, via `GetSepaTransfersAsync` |
| `/api/backdoor/finance/expense-recon?year=` | read | `/Finance/ExpenseRecon` as JSON — totals, lines, orphans, members with open transfers — via `IFinanceService.GetExpenseReconAsync`. Finance admins only; carries no IBAN field. The controller orders available years newest-first, lines by problem/status/newest date, orphans newest-first, and members warning-first then ordinal name ignoring case |
| `/api/backdoor/finance/holded-sync` | read | Holded's purchase-document sync state (`IHoldedService.GetPurchaseDocumentsAsync`) plus the docs Finance could not attribute (`IFinanceService.GetUnmatchedAsync`); no creditor-binding count |
| `/api/backdoor/tasks/bulk` | write | `POST`: loads a whole set of tasks, or checks it with `dryRun`, via `ITaskWrite.BulkLoadAsync`. The key owner needs `Tasks.Manage` on every team the payload names (403 otherwise, nothing loaded; a team that does not exist gets the same 403). Every problem in the payload comes back at once as 422; nothing is created unless there are none. An unknown JSON field is a 400, so a misspelt `dryRun` never loads for real. Loading a payload twice creates the tasks twice. Shape and rules: Tasks' `Docs/Tasks.md` |
| `/api/backdoor/notifications` | read | The key owner's unread notifications, newest first, and the live meters their roles unlock, via `INotificationInboxRead`. Polling marks nothing read |
| `/mcp` | MCP | The MCP endpoint (stateless HTTP), signed in with an API key or a "Sign in with Humans" token. `tools/list` shows only the gateway, `find_tools`, `describe_tool`, `read` and `write` (any connected member), and the initialize instructions say to call `find_tools` first; every other tool is found and run through the gateway, which admits only the tools whose rule admits the caller; see [`features/mcp.md`](features/mcp.md). Backdoor's own tool: `hello` (Admin and Board), which returns a greeting, the server's address, environment and version, and the caller's id, name, roles and how they signed in. Other sections own their tools and authorization; [connection use cases](features/mcp.md) describe setup and revocation. A GET whose `Accept` asks for `text/html` (a browser) is answered anonymously with an instructions page (`BackdoorController.McpAddress`: the address, how to add it in Claude, Claude Code and Codex, a link to `/Backdoor`); every other request reaches the endpoint unchanged |
| `/Backdoor` | Key page | Anyone a key scope admits makes, rotates and revokes their own keys; a member only Member admits sees the page as "Connected apps", with no key form or list; Admin and Board see every key, and Admin creates, rotates and revokes anyone's. Also shows the MCP address, and lists connections with Revoke (own; Admin revokes anyone's). Linked from the admin nav (Admin and Board only) and from the connection-approved notification, which goes to whoever approved |
| `/Backdoor/OAuth/Authorize` | Approval page | Cookie sign-in. The "Sign in with Humans" page: names the app (a known client's name, else the host of its metadata address, never the name its document claims) and the return address's host, Allow or Deny with antiforgery. Anyone no scope admits is sent to the access-denied page |
| `/api/backdoor/oauth/token` | public | OpenIddict's token endpoint: code and refresh grants for the registered client, PKCE required |
| `/.well-known/oauth-protected-resource`, `/.well-known/oauth-authorization-server`, `/.well-known/openid-configuration`, `/.well-known/jwks` | public | Discovery: where the MCP endpoint's sign-in lives |

Authentication is the `X-Api-Key` header on every `/api/backdoor/*` request, checked by the `BackdoorApiKey` authentication scheme (`BackdoorApiKeyHandler`). It is never a default scheme, so a key signs nobody in to the browser pages, and the browser cookie is never accepted under `/api/backdoor/*`. The REST routes have no anonymous endpoint. The MCP endpoint also takes a "Sign in with Humans" bearer token (OpenIddict validation), and the token and discovery endpoints are public by necessity.

## Actors & Roles

| Actor | Capabilities |
|-------|--------------|
| Owner of an active key | The controllers whose scope admits them, acting as themselves and scoped to their own roles |
| Any member the Member scope admits | Connects an app through "Sign in with Humans" and sees and revokes their own connections at `/Backdoor`. No keys |
| Anyone a key scope admits | Makes, rotates and revokes their own keys at `/Backdoor`. Below Admin and Board, a key expires 30 days after it is made or rotated |
| Board member | All of the above, with keys that never expire. Reads every key at `/Backdoor` (owner, label, prefix, dates); never a key value |
| Admin | All Board capabilities. Additionally: creates a key for any Admin or Board member, and rotates or revokes anyone's key |

## Invariants

- A key resolves to exactly one human, and that human is installed as the request principal — `ClaimTypes.NameIdentifier` plus one `ClaimTypes.Role` claim per active role assignment — so every write records a real actor and every log line is enriched with them. Issues scopes every read and write to the owner itself, from Auth's role cache rather than the claims (see below), and the Notifications read passes the whole principal on so its meters are role-gated the same way the bell is; Agent, Logs, Store, and Surveys reads do not. Finance's routes authorize imperatively: each action calls `IAuthorizationService.AuthorizeAsync` against the installed principal — `FinancePolicies.Manage` for the finance-wide routes (creditor accounts, ledger, category map, SEPA transfers, expense reconciliation, Holded sync), and `PolicyNames.ExpenseReportView` (a named policy Expenses' own `ISectionPolicies` registers, wrapping its internal `ExpenseReportOperationRequirement(View)`/handler) for a single report or attachment — the same check `ExpensesController` uses, not a bespoke Backdoor check.
- The database never holds a plaintext key. `BackdoorApiKeyService` hashes on the way in and compares hashes on the way out.
- A key only works for someone a scope admits **whose account state is `Active`**, and only until its `ExpiresAt` — checked at creation, at rotation, **and on every authentication**. Each controller then checks its own scope: a good key whose owner that scope does not admit is 403, and a controller declaring no scope answers 403 to everyone. A role that expires, is revoked, or is swept by account deletion stops the key working on the next request, and so does suspension, which moves `users.State` while deliberately leaving role assignments standing. The row is refused, not revoked, so restoring the role or lifting the suspension restores the key. The key page shows such a key as **Disabled** and withholds Rotate, since rotation applies the same test. An expired key shows as **Expired**; rotating it is how it is renewed.
- Only the owner or a full Admin creates, rotates or revokes a key. The key and connection services enforce it on every mutation using the supplied principal: the caller's own credential, or the `AdminOnly` policy for anyone else's. Audit attribution comes from that principal. A refused key mutation returns `NotAllowed`; a refused connection revoke returns the same false result as a missing connection.
- Create and revoke both write an audit entry naming the key and its owner (`BackdoorApiKeyCreated` / `BackdoorApiKeyRevoked`); a rotation is recorded as a revoke followed by a create. Entries written before the rename carry `BackdoorApiKeyIssued`, still declared so they resolve.
- Every controller here is an orchestrator: it calls another section's contracts interface and formats the result. None of them touch a repository or a `DbContext` other than through `IBackdoorApiKeyRepository`.
- A key-authed principal carries the `BackdoorApiKey` authentication scheme (`BackdoorApiKeyHandler.SchemeName`) and only the owner's id from the handler. The Shell's claims transformation adds roles and account state, as for any sign-in, so a key and a browser session for the same person look the same to every later check. The Shell's onboarding gates (`NameRequiredFilter`, `MembershipRequiredFilter`) skip REST key requests because every key-authed controller is `[AllowAnonymous]`, rather than redirecting a JSON client to an HTML page; the MCP endpoint is not MVC, so the gates never see it.
- The MCP endpoint's policy names only the Backdoor schemes (`BackdoorMcpCaller`: the key scheme when an `X-Api-Key` header is present, else OpenIddict token validation) and requires that some scope admits the caller, read fresh on every request. A tool is found, described and run only when it declares `[BackdoorScope]` and that scope admits the caller, or carries the standard `[Authorize]` rule, which the SDK's authorization filters then enforce for the MCP caller (`McpToolScopeGate`); a tool with neither is hidden and refused, so the SDK's own default, which allows any tool without a rule, never applies. A tool whose service throws Base's `AccessDeniedException` answers the same `InvalidRequest` protocol error as the gate's own refusal; an `[ApiController]` route answers it with a JSON 403 from the Shell's `AccessDeniedExceptionFilter`. Stateless transport: nothing is held between calls.
- The server's own tool collection holds only the gateway (`McpGateway`), so `tools/list` stays the same size however many tools sections add, and a direct `tools/call` of any other name is refused as unknown by the SDK itself: one way in keeps the read/write split meaningful to a client's permission prompt. Promoting a tool back onto the list is Peter's call. The gateway decides admission by running the server's own `tools/call` filter lists (`CallToolFilters` and `CallToolWithAlternateFilters`, which hold the scope gate and the SDK's `[Authorize]` check) around the inner tool as the same caller, with a stand-in for the tool when only finding or describing; so no filter may act, only admit or refuse. A tool the caller may not use gets the same `Unknown tool` error as a missing one, from `describe_tool`, `read` and `write` alike. `read` runs only tools annotated `ReadOnly = true`, `write` only the others.
- A "Sign in with Humans" token is made out to this host's MCP address, worked out per request from the forwarded scheme and host, and the approval page refuses a request for any other resource. The token's `sub` is the person's id and also becomes `ClaimTypes.NameIdentifier`, so the Shell's claims transformation adds roles and state exactly as for a key.
- The approval page always asks; nothing is approved silently, even for a returning person. Allow creates a permanent connection, writes `BackdoorConnectionApproved` and notifies the person.
- Token validation checks the stored token and connection on every call, so a revoked connection stops its access and refresh tokens at once. Access tokens last one hour, refresh tokens 30 days, not sliding.
- MCP tools give burner names, never emails or other contact details. They return typed records with no output schema, and the gateway turns the JSON into Markdown (`McpMarkdown`), which costs an agent a fraction of the tokens: a list of records is a table, one record is `key: value` lines (empty fields left out, an empty list says `none`) with a table after them for each list of records it holds, a `null` result says `Not found.`, an empty list `None found.`, and text that is not a JSON object or list passes through. `McpToolBudgetTests` caps the gateway's list plus the initialize instructions at 400 tokens and each tool's `describe_tool` answer at 200. Dates go out as ISO text (`ToIso8601`): the MCP library's serializer knows no NodaTime and writes an `Instant` as `{}`, and the same test class fails any tool whose result holds a date type.
- Creditor-account JSON orders each account's bindings and unresolved bindings by creation time ascending. Finance supplies the timestamp metadata; the JSON binding fields remain unchanged.
- The notifications JSON projection orders unread rows newest first and visible meters by priority descending. Notifications supplies the role-filtered data and priority metadata; the JSON meter fields remain label, count and link.
- The Holded-sync JSON projection orders unmatched documents by document date descending, matching Finance's unmatched queue. Finance supplies date metadata without imposing list order; the JSON document fields remain unchanged.
- Direct IBAN masking strips presentation separators, including no-break spaces, tabs and wrapped lines, before retaining the visible prefix and suffix.
- Finance response text redaction recognizes valid human-formatted IBANs even when whitespace or hyphens split the country code and check digits.
- The key and connection services read the signed-in caller themselves through `BackdoorCaller` (no actor parameter) and scope lists to them by their roles in the role table: Admin and Board see every row, while others see only their own. Service rows carry `ViewerMayManage`; key rows also own `IsUsable` and `IsRotatable`. The controller sorts and renders those rows without re-evaluating the rules.
- The operator key list renders owner identity through `Human` without profile links. Picker labels and eligibility remain separate from key-row attribution; key status and actions use the stored owner ID.
- API-key timestamps on the operator key page use the shared display formatter in Europe/Madrid time, with date ordering and month names following the UI culture; unused or unbounded timestamps still read "never".
- Surveys response exports pass the authenticated API key owner to the Surveys service for its disclosure audit (survey id and row count); requests without an actor cannot export.
- Surveys Markdown response exports use the owning section’s table escaping, preserving literal backslashes and pipes in prompts, names and answers within their cells.
- Surveys definition JSON carries the full question graph, including comment prompts and trigger option values, ranked ballot settings, and unavailable candidate values supplied by Surveys.
- Surveys aggregate JSON orders questions by authored page and position, and choice option counts by authored option position, using owner-supplied metadata without adding JSON fields.
- Surveys response timestamps use the shared ISO-8601 UTC formatter; the `since` filter parses with `DateFormattingExtensions.Iso8601InstantPattern`.
- Surveys response exports preserve the owning section's privacy rules: closed Asociado ballots have no identity or submission timestamps and order by response id. A `since` filter cannot match their suppressed timestamps.
- JSON triage writes reject undefined issue categories and issue statuses with HTTP 400 using shared localized validation; defined names and numeric values remain accepted.
- Issue status JSON bodies require an explicit `Status` property. Missing status fails JSON binding with HTTP 400 before triage; explicit numeric zero remains valid. Issue-creation JSON likewise requires an explicit `Category`; omission cannot create a Bug by default. It also requires an explicit `ReporterUserId`: empty and unknown IDs return HTTP 400 before issue creation.
- Every `/api/backdoor/issues/*` route is fetched as the key's owner — id and roles — so a Board-only key lists the Board-only queue, and an issue whose id it happens to hold but whose queue would not list it is a 404 to read, to comment on and to patch. Issues enforces that itself, on the same `IssueSectionRouting.CanHandle` the browser reads, so a key reaches exactly as far as its owner does in the browser.
- The expense list scopes the key owner's own reports by their id (a merge moves reports to the
  survivor). List rows carry the payee name and masked IBAN for
  every row the owner may view, and load no payment timeline for non-finance viewers.
- Expense-report list and detail JSON both include `createdAt` as ISO text, including drafts with no `submittedAt`.
- `/api/backdoor/finance/expense-reports` lists exactly the key owner's `/Expenses/Review` queue (unscoped `GetReviewQueueAsync(ct)` candidates filtered by the owner’s report View authorization and the existing active-year category scope before metadata is projected, narrowed by `year`/`status`). A report or attachment the owner's `View` check refuses is a 403, not a 404 — unlike Issues, a machine caller here is told a resource exists but is denied, since the finance-wide routes already disclose that much. Request cancellation remains on data reads; in-memory report filtering adds no per-report cancellation checkpoint.
- Every `PATCH /api/backdoor/issues/{id}/*` answers the same way whichever field moved: `{success:true}`, 404 for a missing item, 422 carrying the service's reason for a rejected change.
- Issues mutations map owner-section results to 404 for missing/inaccessible issues, 422 for rule refusals, and 500 for dependency failures. Comment posting uses an explicit missing result. Exceptions and their diagnostic text never select 404/422 or enter the response body.

## Negative Access Rules

- A browser opening `/mcp` **cannot** reach the MCP endpoint or any data: it gets the public instructions page only, and an MCP client (any request not asking for HTML) never gets that page.
- A caller with no `X-Api-Key` header **cannot** reach any endpoint — 401. A signed-in browser session without a key gets the same 401 at the MCP endpoint.
- A request carrying both an `X-Api-Key` header and an `Authorization` header **cannot** reach the MCP endpoint — 401, so two people's rights never merge.
- A person no scope admits **cannot** approve a connection — sent to the access-denied page from the approval page, and no connection is written.
- A revoked connection's tokens **cannot** reach the MCP endpoint (401) or refresh (400).
- A non-Admin **cannot** revoke someone else's connection; it reads as missing.
- A key owner **cannot** find, describe or run an MCP tool whose scope does not admit them, nor any tool that declares no scope: `find_tools` leaves it out, and `describe_tool`, `read` and `write` answer exactly as for a tool that does not exist.
- No caller **can** call a tool other than the gateway directly by name (`Unknown tool`), run a write tool through `read`, or a read tool through `write`.
- A key whose owner lacks `Tasks.Manage` on any one team in a bulk-load payload **cannot** load any of it — 403 naming those teams, and a reference that matches no team is named the same way, so the answer never tells an unknown team from an unmanaged one; the payload is not checked further and nothing is created.
- A caller with an unknown or revoked key **cannot** reach any endpoint — 401, deliberately indistinguishable from the above. There is no "server not configured" status: keys are rows, not environment variables.
- An admin **cannot** recover a key's plaintext after creation, their own included.
- A former Admin or Board member **cannot** keep using a key created while they held the role — 401 from the next request on, once no scope admits them.
- An owner below Admin and Board **cannot** use a key past its expiry — 401 — and **cannot** reach an Admin and Board controller (logs, agent, issues, surveys, store, finance, notifications) — 403.
- A suspended Admin or Board member **cannot** use their key: the Backdoor API is exempt from the onboarding gates the account-status wall runs through, so eligibility is the only thing standing between a suspended account and the API.
- A member only the Member scope admits **cannot** be given a key, however the request is made, and is never shown the key form; a member no scope admits is sent to the access-denied page from `/Backdoor`.
- A non-Admin **cannot** create, rotate or revoke someone else's key, Board included.
- Backdoor **cannot** read another section's tables. Anything it serves comes from that section's published contracts interface.

## Triggers

- On create: an audit entry (`BackdoorApiKeyCreated`), and the plaintext is surfaced once through TempData to the key page.
- On revoke: an audit entry (`BackdoorApiKeyRevoked`) and `RevokedAt`/`RevokedByUserId` stamped.
- On rotate: revoke of the old key, then creation of a replacement carrying the same owner and label — two audit entries.
- On every successful authentication: `LastUsedAt` stamped on the key. An expired key, or one whose owner is no longer eligible, authenticates nothing and is not stamped.
- On GDPR erasure: the human's keys are hard-deleted, and they are detached as the creator or revoker of anyone else's — the row belongs to its owner, not to the admin who handled it.
- On account merge: the eliminated account's keys, and its actor columns, fold onto the survivor. Its connections are revoked instead, each with an audit entry, since their tokens carry the old id; the person reconnects.
- On connection approval: an audit entry (`BackdoorConnectionApproved`) and a notification to the person (`BackdoorConnectionApproved` source, System category).
- On connection revoke: the connection and its tokens set to revoked, and an audit entry (`BackdoorConnectionRevoked`).
- On GDPR erasure: the person's connections and tokens are deleted.
- Daily at 03:40 (`backdoor-oauth-prune`): spent, expired and orphaned tokens and dead connections older than a day are deleted.

## Cross-Section Dependencies

- **Audit actions:** declared on `BackdoorAuditActions` (`src/Sections/Humans.Backdoor/BackdoorAuditActions.cs`), one `AuditActionDefinition` each, written through `IAuditLogService`: `BackdoorApiKeyCreated`, `BackdoorApiKeyRevoked`, `BackdoorConnectionApproved`, `BackdoorConnectionRevoked`, and the retired `BackdoorApiKeyIssued` (no longer written).
- **Agent**: reads transcripts via `IAgentTranscriptRead` (`Humans.Agent.Contracts`).
- **Issues**: reads and triages via `IIssueTriage` (`Humans.Issues.Contracts`).
- **Surveys**: reads definitions, exports and aggregates via `ISurveyAnalysisRead` (`Humans.Surveys.Contracts`).
- **Store**: reads the accounting export — order lines, settled payments and order history per year — via `IStoreAccountingRead` (`Humans.Store.Contracts`). Any active key may read order lines and payments; order history needs an owner who can administer the Store.
- **Expenses**: reads reports, lines, attachments and the review queue via `IExpenseReportService` (`Humans.Expenses/Contracts`, not the contracts leaf: a section reference, since `IExpenseReportService` itself lives there, not in a separate `.Contracts` project). Gated per route (see Invariants).
- **Finance**: reads creditor accounts, ledgers, the category map, SEPA transfers and the expense reconciliation via `IFinanceService` (`Humans.Finance.Contracts`). `FinancePolicies.Manage`-gated. Expense-reconciliation responses order each member's open transfers by generation time, oldest first, in the response projection.
- **Holded**: `IHoldedService.GetPurchaseDocumentsAsync` for the purchase-document sync state on `holded-sync` (`Humans.Holded`'s `Contracts/` folder, a section reference).
- **Budget**: `IBudgetService.GetYearByIdAsync` for the budget-year label (e.g. "2026") an expense report is booked to, for the year filter/field.
- **Tasks**: loads a set of tasks via `ITaskWrite` (`Humans.Tasks/Contracts`, a section reference). Before calling it the controller checks `Tasks.Manage` on every team in the payload through `IPermissionService` (`Humans.Permissions`), finding each team by slug or id through `ITeamService` (`Humans.Teams.Contracts`) and passing Tasks the id it checked; Tasks holds every other rule. A refusal is logged at Warning.
- **Notifications**: reads the key owner's unread inbox and meters via `INotificationInboxRead` (the `Humans.Notifications.Contracts` leaf, so Backdoor never references the Notifications section project). Rows are the owner's own; meters follow the owner's roles.
- **Permissions**: `IPermissionService.GetOwnersAsync` admits the Tasks scope in `BackdoorApiKeyService.AdmitsAsync`, besides the controller's `HasAsync` check named under Tasks.
- **Auth**: `ISystemRoleService.GetActiveForUserAsync` supplies the roles for the Admin and Board scope check (`ResolveOwnerAsync` at sign-in, `AdmitsAsync` per route or tool). The principal's role claims come separately from the Shell's claims transformation, so a call reads roles more than once; scope decisions use only the service's own lookups, never the claims. `BackdoorApiKeyService.GetOwnerCandidatesAsync` starts from the active Admin and Board role sets and applies the same owner eligibility and scope checks as key creation. The controller resolves their names and sorts them for the dropdown. Each listed key's usable/refused badge reads `BackdoorKeyRow.IsOwnerEligible`, which `ListAsync` computes with the same eligibility test as authentication.
- **Audit**: `IAuditLogService.LogAsync` for the key and connection lifecycle.
- **Notifications (send)**: `INotificationEmitter.SendAsync` tells a person a connection was approved, through the `BackdoorConnectionApproved` source.
- **Gdpr**: `IUserDataContributor` — `backdoor_api_keys` is user-keyed, so the section owes an Article 15 slice (`BackdoorApiKeyService.BackdoorApiKeys`, hash excluded) and an Article 17 erasure. `backdoor_oauth_connections` likewise: `BackdoorConnectionService` exports the slice `BackdoorConnections` and erases the person's connections.
- **Users**: `IUserService.GetUserInfoAsync` for the account-state half of key eligibility and `GetUserInfosAsync` for display names on the admin page and on the API's issue, agent and finance projections (the finance report detail reads its one submitter through `GetUserInfoAsync`); `GetUserInfoAsync` also names the caller in the `hello` tool; Issues checks that the reporter exists when creating an issue; `IUserMerge` to fold an eliminated account's keys onto the survivor.
- **Base**: `InMemoryLogSink` behind `/api/backdoor/logs`.

No section depends on Backdoor. It is a leaf, and deliberately so — the fan-in would otherwise be a cycle. The Shell references nothing in it.

## Architecture

**Owning services:** `BackdoorApiKeyService`, `BackdoorConnectionService` (with OpenIddict's managers calling the Backdoor stores)
**Owned tables:** `backdoor_api_keys`, `backdoor_oauth_connections`, `backdoor_oauth_tokens`
**Status:** (A) Migrated — created at this shape in nobodies-collective/Humans#1128 (2026-08).

OpenIddict uses Backdoor's custom stores over `IBackdoorOAuthRepository`. Its EF stores would bypass the repository boundary and require concurrency tokens, so they are not used (Peter, 2026-11-26). OAuth clients are never registered at run time (no dynamic registration). `humans-claude` is the one client in code (`BackdoorOAuthClients`), kept for connections made with it. Every other client is a Client ID Metadata Document (CIMD): its id is an https address on a name, default port, with a path, and `BackdoorClientMetadataReader` fetches it (public addresses only, checked on the address dialled; 5 s; 16 KB; no redirects) and accepts it only when its `client_id` equals that address, it lists https or loopback-http return addresses, and it asks for no secret. A good document is kept an hour. Loopback return addresses match on any port (RFC 8252 7.3, `BackdoorOAuthClientManager`); others match exactly. Discovery advertises `client_id_metadata_document_supported` and the `none` token auth method, without which apps fall back to registration and fail.

### Cross-section read interface

None. No other section consumes Backdoor; its whole surface is HTTP, and its service interface is section-internal.

| Read interface | Methods | Notes |
|---|---:|---|
| — | — | Not cross-section-consumed |

- `BackdoorApiKeyService` never imports `Microsoft.EntityFrameworkCore`; `IBackdoorApiKeyRepository` (Singleton + `IDbContextFactory`, per *Repository rules* in `design-rules.md`) is the only path to the table.
- Rotation changes the old row's revocation fields and inserts its replacement in one repository `SaveChangesAsync` call. A concurrent or already-revoked old key writes neither row, so a failed rotation never strands its owner without a credential.
- **Decorator decision** — no caching decorator. Key lookups are one indexed hash probe per API request at a handful of requests per minute, and a cache would have to be invalidated on every revoke to stay correct about the thing that matters most.
- **Display stitching** — `IUserService.GetUserInfosAsync`.
