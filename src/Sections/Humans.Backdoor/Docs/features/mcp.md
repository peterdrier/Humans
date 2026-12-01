# Backdoor MCP server (v0.1)

## Business Context

Scheduled Claude jobs and Claude Code already talk to Humans through the Backdoor REST routes, but each agent has to be told which routes exist and build every call itself. An MCP endpoint lets an agent connect to one address, ask what it may do, and call named tools. v0.1 proves the two ways in and nothing else: an API key (jobs, Claude Code) and "Sign in with Humans" (the Claude apps), plus one `hello` tool that says who you are.

Peter's rules for it (2026-11-26): nobody gets more through MCP than they have in the app; both ways in resolve to the same person, with roles read fresh on every call; tools are refused unless they say who they are for; audit entries name the person, never a service.

## User Stories

**As the owner of an API key,** I add `https://<host>/mcp` to Claude Code with my key in the `X-Api-Key` header, and `hello` answers with my name, my roles and that I came in with a key.

**As a person some scope admits, using the Claude app,** I add the same address as a custom connector with the client id from my API keys page, a Humans tab opens, I sign in the usual way, press Allow, and `hello` answers with who I am and that I came in through "Sign in with Humans". I stay connected until the connection's 30 days run out, I disconnect, or it is revoked.

**As that person,** I see my Claude connections on the API keys page beside my keys and can revoke any of them. Admin can revoke anyone's.

**Nobody else gets in:**
- No key or token → 401. A browser cookie alone → 401: the endpoint never accepts the cookie, so a page in a signed-in browser cannot drive it.
- A key or token whose owner no scope admits any more (role gone, suspended, expired key) → refused on the next call, even though the client still holds it.
- A tool that declares no rule (no scope and no `[Authorize]`) is neither listed nor callable, for anyone.
- A tool whose rule does not admit the caller is not listed, and calling it by name is refused.

## How it works

### One sign-in scheme for keys

The key check is an ASP.NET authentication scheme, `BackdoorApiKey`. The handler reads `X-Api-Key`, resolves it through `IBackdoorApiKeyService.ResolveOwnerAsync` (hash lookup, active account, some scope admits, not expired, last-used stamped) and returns a principal carrying only the owner's id. The Shell's claims transformation then adds roles and account state, exactly as for a cookie sign-in, so a key principal and a browser principal for the same person are the same shape.

The REST controllers are `[AllowAnonymous]` and carry the filter, so the onboarding gates skip them. The filter asks the scheme for the principal, then checks the controller's scope.

### The MCP endpoint

- Official C# SDK, `ModelContextProtocol.AspNetCore`, stateless HTTP transport (nothing held between calls). Mapped at `/mcp` through Backdoor's `ISectionEndpoints`.
- The endpoint's policy names only the Backdoor schemes (the key, and the sign-in token below), never the cookie, and requires that some scope admits the person. No CORS policy.
- Backdoor's own tools carry `[BackdoorScope]`. Other sections own their tools (a `Mcp/` folder registered from their `Section.cs`) and carry the standard `[Authorize]` rule, which the SDK's authorization filters enforce for the MCP caller, never the browser cookie. Two request filters run on every `tools/list` and `tools/call`: a tool with neither rule is hidden and refused, a tool whose rule does not admit the caller is hidden and refused.
- A section tool holds no permission check of its own: it calls the same service the page calls, and that service decides what the caller may see. Tools give burner names, never emails or other contact details.
- Tools return JSON as text, with no output schema: the schema roughly tripled the tool list's size, and the list sits in every connected agent's context. `McpToolBudgetTests` caps the list at 800 tokens for a plain member and 1,000 for everything. Dates go out as ISO text (`ToIso8601`): the library's serializer knows no NodaTime and writes an `Instant` as `{}`, and the same test class fails any tool whose result holds a date type.
- `hello` (scope Admin and Board) returns a greeting, which server answered (its address, environment and version, so production and staging can't be mixed up), and the caller's id, name, active roles, and which way they came in.

### "Sign in with Humans" (OAuth)

Humans becomes an OAuth authorization server for the Claude apps only, using OpenIddict, with its data in Backdoor's own tables (Peter's choice, below).

- Authorization code with PKCE (S256), and rotating refresh tokens. One public client, the Claude apps (client id `humans-claude`, return address `https://claude.ai/api/mcp/auth_callback`), registered in code. No client secrets, no dynamic registration. Claude Code stays on keys.
- The person types that client's id into Claude's connector dialog, so the API keys page shows the id and the steps. (Accepting Anthropic's client metadata address as the id would remove that step; not in v0.1.)
- Tokens are made out to this host's MCP address, worked out per request from the scheme and host (forwarded headers are on, so this is the public address), and are refused anywhere else, REST routes included. Production and staging each issue and accept only their own. Only `offline_access` is granted; Claude's other requested scopes are ignored.
- Access token one hour; refresh token 30 days, not sliding. Tokens use the app's Data Protection key ring, already kept in the database, so a deploy does not drop every connection.
- Token validation checks the stored token and connection on every call, so a revoked connection stops at once, refresh included. OpenIddict handles the token endpoint itself; the MCP policy still checks on every call that some scope admits the person.
- The token's `sub` becomes the principal's user id, so the Shell's claims transformation adds roles and state exactly as for a key. A merged-away id never acts as the survivor: the merge revokes its connections, so its tokens fail validation.
- A request carrying both a key and a token is refused, so two people's rights never merge.
- The approval page is a Backdoor page behind the normal cookie sign-in, localized, with antiforgery on Allow and Deny. It refuses anyone no scope admits, always asks (never approves silently), names Claude and the return address, and says to allow only a sign-in you started yourself just now. Allow writes an audit entry and sends the person a notification.
- The MCP endpoint answers 401 with the standard pointer (`WWW-Authenticate` naming `/.well-known/oauth-protected-resource`), which is how the Claude app finds the sign-in. The discovery documents are public by necessity, so the endpoint stops being unadvertised.

**Where OpenIddict keeps its data (Peter chose, 2026-11-26).** Its ready-made EF stores read and write the DbContext outside any repository, and every one of its tables carries a concurrency token, both against hard rules. So OpenIddict gets our own stores over a Backdoor repository: the tables are ours, `backdoor_*` named, with no concurrency tokens.

### Connections

A connection is one person's authorization for the Claude apps. The API keys page lists the person's connections (client, connected at) beside their keys, with Revoke, which stops it at once and writes an audit entry. Admin sees and revokes everyone's, as with keys. A daily job prunes expired tokens.

GDPR: export lists a person's connections; erasure deletes them; an account merge revokes the eliminated account's connections with an audit entry (the person reconnects), since the tokens carry the old id.

## Data Model

- Keys: `backdoor_api_keys`, columns in [`Backdoor.md`](../Backdoor.md).
- Sign-in: applications come from code; authorizations (`backdoor_oauth_connections`) and tokens (`backdoor_oauth_tokens`) in Backdoor tables, carrying the person's id as subject. Columns in [`Backdoor.md`](../Backdoor.md).

### Tools

| Tool | Section | Who | Returns |
|---|---|---|---|
| `hello` | Backdoor | Admin and Board | Who you are and which server answered |
| `notifications` | Notifications | any member | Your unread notifications as the bell shows them: a count per source, the newest items, your to-do counters. Marks nothing read |
| `my_calendar` | Calendar | any member | Your own calendar feed for the next 1 to 90 days, repeating items included |
| `camps` | Camps | any member | The camps published for a year: name, blurb, vibes, whether they take members. No contacts |
| `issues`, `issue` | Issues | any member | The issues your Issues pages show you (your reports, plus your queue if you handle issues); one issue with its conversation and history |

All are read-only.

## Not yet

- Write tools. Each comes with the page's own rule, the made-through-Backdoor mark below, and a test that the wrong person is refused.
- Marking audit entries as made through Backdoor. `hello` writes nothing; the flag comes with the first write tool.
- Keys or connections narrower than their owner (for example read only).
- A per-key or per-connection rate limit. Calls share the per-IP limit, so the Claude apps share Anthropic's addresses' budget.
- The three Backdoor routes that give Admin and Board more than their pages (Peter, 2026-11-26: later).

## Related

- Research write-up: https://claude.ai/artifact/1KfVAzXaBcntkPwJdMFXNZ
- Routes and gating: [`Backdoor.md`](../Backdoor.md), [`authorization.md`](../authorization.md).
