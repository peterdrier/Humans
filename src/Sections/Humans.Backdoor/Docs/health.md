<!-- freshness:triggers
  src/Sections/Humans.Backdoor/**
  tests/Humans.Backdoor.Tests/**
-->

# Backdoor — Target Shape

Derived fresh each section-doctor run, before any scan. What the section *should* be, not a
summary of what it is.

## 1. What the section does

Lets a program act as one named person. There are two ways in: a personal key the person makes on
one page (its plaintext appears once and never again), and "Sign in with Humans", where the person
signs in to Humans in a browser tab and presses Allow for the Claude apps. Either way, everything
the program then does is attributed to that person, with that person's rights and nothing more.

Who may hold a key or a connection is decided by a short list of scopes, each naming a group of
people: today, Admin and Board, and people who manage tasks on some team. The decision is re-read
on every request: a lost role, a suspension or a passed expiry refuses the credential without
destroying it. Keys of owners outside Admin and Board lapse a month after they are made or renewed.

What a key opens is a fixed set of read and write surfaces borrowed from other parts of the app: the
in-memory log tail, agent conversation transcripts, the issue queue, survey definitions with their
responses and aggregates, the Store's accounting export, the bookkeeping side of expenses and
Holded, the owner's own notification inbox, and a bulk loader for tasks. A key or a sign-in also
opens one MCP endpoint, where a client asks which tools it may use. None of that data is this
section's; it owns only the credentials. Where the browser would scope or gate a page by who is
looking, the credential is scoped and gated the same way, as its owner.

## 2. The shapes

| # | Shape | Where it appears | Notes |
|---|---|---|---|
| S1 | **Key lifecycle** — create, rotate, revoke, list | `/Backdoor` | The section's own domain. HTML, cookie sign-in; own keys for anyone a scope admits, anyone's for Admin |
| S2 | **Connection lifecycle** — approve, list, revoke | `/Backdoor/OAuth/Authorize`, `/Backdoor` | OpenIddict drives the protocol; the section owns the approval page, the stores and the revoke |
| S3 | **Authenticate a credential** — presented key or token → a person | the key scheme, the REST filter, the MCP endpoint policy | One eligibility test behind all three |
| S4 | **Gate by scope** — does this controller or tool serve this person | the REST filter, the MCP tool filters | Deny by default: no declared scope is refused |
| S5 | **List a queue or a register, filtered** — parse and clamp query, delegate, sort, project | logs, agent conversations, issues, surveys, store lines, payments and order history, expense reports, creditor accounts, category map, SEPA transfers, notifications | One shape |
| S6 | **Fetch one item in full, or its sub-collection** | issue (+ comments, screenshot), conversation (+ messages), survey definition, responses and aggregates, expense report (+ attachment), creditor ledger, Holded sync state, expense reconciliation | 404 on missing; 403 where the served section's policy refuses |
| S7 | **Write through the served section** — validate, delegate with the owner as actor, map the result | issue create, comment, four field patches; tasks bulk load | The served section owns every rule |
| S8 | **MCP tool** | `hello` | The first of a kind; later tools follow S4 and call the same contracts the REST routes call |
| F1 | **User-data fan-outs** — export slice, erasure, merge fold | the key service, the connection service | Owed because both tables are person-keyed |
| J1 | **Prune spent sign-in rows** | the daily prune job | Housekeeping only; no audit entry |

What follows from the table:

- **S1 to S4 plus F1 and J1 are the whole of Backdoor's own logic.** S5 to S8 are translation:
  parse, authorize through the served section's own policy, delegate to that section's contracts
  interface, shape JSON. A rule that lives in a controller here is a rule in the wrong section.
- **One eligibility test.** Who may hold a credential, who may approve a connection, who passes
  the MCP endpoint and who authenticates on each request is the same test; a second copy would
  drift.
- **Authorization on S5 to S7 is borrowed, never invented.** Where a surface is gated, the gate is
  the served section's own scoping (a viewer passed to Issues, a principal passed to Notifications)
  or its own named policy or permission (Finance, Expenses, Store, Tasks).

## 3. Structure

```
Authentication/   the key scheme — S3
Filters/          the REST filter: key scheme, then the controller's scope — S3, S4
Mcp/              the tool scope gate and the tools — S4, S8
OAuth/            OpenIddict's stores over Backdoor's tables, the code-registered clients — S2
Services/         the key service, the connection service, the scope enum — S1, S2, S3, F1
Jobs/             the prune job — J1
Data/             one context, two repositories over three tables, their migrations
Domain/           three entities
Models/           the two pages' view models
Controllers/      BackdoorController (S1, S2 revoke), BackdoorOAuthController (S2 approve),
                  one controller per served section for S5 to S7
Views/            the key page and the approval page
```

- **The project references exactly the assemblies its types come from.** Every one is
  load-bearing or it is not there.
- **A request-shaping default that can never fire is not a safety net.** S3 guarantees a
  principal before any S5 to S7 body runs; a fallback for its absence describes a state the
  filter forbids.

## 4. Invariants

Paths are relative to `src/Sections/Humans.Backdoor/`.

- A presented key resolves to one person, and only that person's id goes on the principal
  (`Authentication/BackdoorApiKeyHandler.cs:42`); at most one row matches a hash
  (`Data/Configurations/BackdoorApiKeyConfiguration.cs:17`). A key sent with an `Authorization`
  header is refused (`Authentication/BackdoorApiKeyHandler.cs:35`).
- The database never holds a plaintext key: only the hash and a 12-character prefix are stored
  (`Services/BackdoorApiKeyService.cs:224`), and resolution looks up by hash
  (`Services/BackdoorApiKeyService.cs:152`).
- A credential works only for an `Active` account that some scope admits — the one test at
  `Services/BackdoorApiKeyService.cs:191`, applied at key creation
  (`Services/BackdoorApiKeyService.cs:54`), rotation (`Services/BackdoorApiKeyService.cs:106`),
  every key request (`Services/BackdoorApiKeyService.cs:155`), every MCP request
  (`Section.cs:172`), the approval page (`Controllers/BackdoorOAuthController.cs:33`) and the
  approval itself (`Services/BackdoorConnectionService.cs:34`). Failing it refuses, never revokes.
- A key past its effective expiry authenticates nothing (`Services/BackdoorApiKeyService.cs:166`);
  a never-expiring key lapses a month after creation once its owner leaves Admin and Board
  (`Services/BackdoorApiKeyService.cs:217`).
- A REST controller serves a person only when its declared scope admits them; no declared scope is
  a 403 (`Filters/BackdoorApiKeyAuthFilter.cs:30`). An MCP tool without a scope, or whose scope does
  not admit the caller, is neither listed nor callable (`Mcp/McpToolScopeGate.cs:48`,
  `Mcp/McpToolScopeGate.cs:38`).
- The MCP endpoint never accepts the browser cookie: its policy names only the Backdoor caller
  scheme (`Section.cs:166`).
- A rotate revokes the old row and inserts its replacement in one save, or writes neither
  (`Data/BackdoorApiKeyRepository.cs:49`).
- Key create and revoke each write one audit entry naming the key and its owner
  (`Services/BackdoorApiKeyService.cs:65`, `Services/BackdoorApiKeyService.cs:78`); a rotate
  writes a revoke then a create (`Services/BackdoorApiKeyService.cs:115`).
- Only the owner or a full Admin creates, rotates or revokes a key or revokes a connection
  (the key and connection services, using the caller's principal and the `AdminOnly` policy).
- The approval page turns a Deny, or any second `decision` value, into a refusal
  (`Controllers/BackdoorOAuthController.cs:58`), and refuses a token for any other resource
  (`Controllers/BackdoorOAuthController.cs:60`).
- A revoked connection stops its tokens on the next call: OpenIddict re-reads the stored token and
  connection on every validation (`Section.cs:143`, `Section.cs:144`).
- An issue is read, commented on and patched as its owner, through the viewer Issues scopes by
  (`Controllers/BackdoorIssuesController.cs:39`); the notification inbox is read for the installed
  principal (`Controllers/BackdoorNotificationsController.cs:27`).
- Finance-wide routes pass `FinancePolicies.Manage`, report routes Expenses' own
  `ExpenseReportView` policy (`Controllers/BackdoorFinanceController.cs:387`,
  `Controllers/BackdoorFinanceController.cs:390`); Store order history needs a Store administrator
  (`Controllers/BackdoorStoreController.cs:94`); a bulk task load needs `Tasks.Manage` on every
  team it names (`Controllers/BackdoorTasksController.cs:80`). Each refusal is a 403.
- No raw IBAN leaves the finance surface: every JSON string and every download filename is
  scrubbed after the action (`Controllers/BackdoorFinanceController.cs:357`,
  `Controllers/BackdoorFinanceController.cs:335`).
- Key erasure hard-deletes the person's keys and detaches them as creator and revoker of anyone
  else's (`Data/BackdoorApiKeyRepository.cs:71`); merge moves every one of those columns onto the
  survivor (`Data/BackdoorApiKeyRepository.cs:90`). Connection erasure deletes the person's
  connections and tokens (`Data/BackdoorOAuthRepository.cs:68`); merge revokes the eliminated
  account's connections instead of moving them (`Services/BackdoorConnectionService.cs:168`).

## 5. Seams

- **Per-key scope.** A key is all-or-nothing across every surface its owner's scopes open. Nothing
  asks for a read-only or single-surface key yet (MCP spec, "Not in v0.1").
- **Role scoping on the unscoped reads.** Agent, logs, surveys and store lines and payments serve
  every admitted key the same rows; nothing narrows them by the owner's roles, and no spec asks.
- **MCP tools beyond `hello`.** Each later tool comes with its scope, its page's own rule and a test
  that the wrong person is refused (MCP spec).
- **Marking audit entries as made through Backdoor.** Arrives with the first MCP write tool.

## 6. Deliberately not done

- **No caching decorator on either service.** A cache would have to be invalidated on every revoke
  to stay correct about the one thing that matters most, and each lookup is one indexed probe.
- **No shared base controller for the Backdoor API.** One controller per served section; collapse
  within a controller, not across them.
- **No auto-revocation on ineligibility.** Refusal is reversible, and a transient role gap must not
  destroy a credential.
- **No FK constraints on the person columns.** Cross-section Guids by rule.
- **No Backdoor-local authorization rule on borrowed surfaces.** A gate here would be a second copy
  of a rule the served section owns.
- **No OpenIddict EF stores.** They write the context outside a repository and carry concurrency
  tokens; the section's own stores over its own repository replace them (Peter, MCP spec).
- **No client registration at run time.** Clients live in code.
- **No nav link to `/Backdoor`.** The page stays unadvertised for every holder; a key is a
  programmatic route to what the person can already do (Peter, 2026-11-22).

## Load-bearing weirdness

- **The section exists to hold routes that serve other sections.** Consolidating every key-authed
  route here is what made one auth model possible.
- **`Humans.Backdoor` references the section assemblies it serves.** Legal because each is reached
  only through a public contracts interface and nothing references Backdoor back: it is a leaf.
- **The account-state half of eligibility is not redundant with the role half.** Suspension moves
  `users.State` and leaves role assignments standing.
- **Every key-authed REST controller is `[AllowAnonymous]`.** That opts it out of the
  authenticated-by-default fallback, which runs before MVC filters, and keeps the Shell's onboarding
  gates from redirecting a JSON caller to an HTML page; the filter is the real gate.
- **The OpenIddict stores read whole tables into memory.** Both tables hold a handful of rows per
  person, pruned daily.
- **`CreatedByUserId` is nullable** so erasure can detach a deleted admin from someone else's key.
- **The finance controller re-serializes its own output** so a field added later cannot forget the
  IBAN scrub.
- **A finance refusal is a 403, an issue refusal a 404.** Issues hides an id outside the owner's
  queue; the finance-wide routes already disclose that the registers exist.
- **The migrations-history table is the section's own**, named per context by `SectionMigrationsHistory.TableFor` in Base.

## History

| Run | Date | Headline | PR |
|---|---|---|---|
| section-doctor | 2026-09-03 | First doctoring: unclamped `?limit=` reaching SQL, a dead project reference, and the untested feedback controller | peterdrier/Humans#1586 |
| section-doctor | 2026-09-29 | Filter wiring pinned on every machine controller; drift from the finance, store and notifications additions cleared | peterdrier/Humans#1860 |
| section-doctor | 2026-11-30 | Store order history answered key callers with a cookie redirect; target rebuilt for MCP, sign-in and the Tasks scope | peterdrier/Humans#2823 |
