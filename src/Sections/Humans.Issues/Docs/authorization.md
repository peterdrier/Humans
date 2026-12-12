# Issues — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `IssuesController` | Class | `[Authorize]` (authenticated) | `[AllowBeforeActiveMembership]` — reachable before Active membership |
| `IssuesController` runtime guards | In-method | `authorization.AuthorizeAsync(User, issue, IssuesOperationRequirement.Handle)` on every mutating endpoint; `Detail` and `PostComment` also ask it, to shape the page and decide whether a comment may resolve | Resource-based (see handler below) |
| `BackdoorIssuesController` (in `Humans.Backdoor`) | Class | `[AllowAnonymous]` + `[ServiceFilter(typeof(BackdoorApiKeyAuthFilter))]` (personal-key auth) | `BackdoorApiKeyAuthFilter` (key-authed agent API at `/api/backdoor/issues` — list, get, create, comment, status, assignee, section, GitHub link; reaches this section through `IIssueTriage`, whose members read the key owner from the caller context and their roles from Auth's role cache, so the service applies the same handle/reporter rule it applies to a browsing session; nothing about the caller is a parameter) |
| `IssuesTool` (MCP `issues`, `issue`, `issue_update`) | Class | `[Authorize]` (authenticated) | No check of its own: `IIssueTriage` reads the caller from the caller context, lets a reporter read and comment on their own issue and only a handler change it |

## Resource-Based Authorization Handler

| Handler | Requirement | Resource | Path |
|---|---|---|---|
| `IssuesAuthorizationHandler` | `IssuesOperationRequirement` (`Handle`) | `IssueDetail` | `Authorization/IssuesAuthorizationHandler.cs` (registered in `Section.cs`) |

The table above covers mutating endpoints. `GET /Issues/{id}` is viewer-scoped too, but the
handler above doesn't gate it — `IssuesService` does: out of the viewer's reach reads as gone,
`GetIssueByIdAsync` returns null, and everything else throws the same "not found" a deleted
issue throws. An id is not an oracle for issues outside the caller's queue.

Every read and write on `IIssueTriage` and the browser's `IIssuesService` reads the caller itself
(`IssuesCaller`): nobody and system callers get nothing from a read and are refused every write and
every filing; a signed-in member outside the issue's reach gets "not found". Filing in the browser
(`SubmitIssueAsync`) files as the caller, with their active roles noted in the context.
`GetDistinctReportersAsync` answers Admins only.

Assignment requires the target to be active and satisfy `IssueSectionRouting.CanHandle` for
that issue's current queue. Being its reporter is insufficient. The browser picker and all
browser, Backdoor and MCP assignment writes apply this rule in `IssuesService`. Transfers
clear an ineligible assignee; live work returns to the owning queue after access loss.
