# Issues — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `IssuesController` | Class | `[Authorize]` (authenticated) | `[AllowBeforeActiveMembership]` — reachable before Active membership |
| `IssuesController` runtime guards | In-method | `authorization.AuthorizeAsync(User, issue, IssuesOperationRequirement.Handle)` on every mutating endpoint; `Detail` and `PostComment` also ask it, to shape the page and decide whether a comment may resolve | Resource-based (see handler below) |
| `BackdoorIssuesController` (in `Humans.Backdoor`) | Class | `[AllowAnonymous]` + `[ServiceFilter(typeof(BackdoorApiKeyAuthFilter))]` (personal-key auth) | `BackdoorApiKeyAuthFilter` (key-authed agent API at `/api/backdoor/issues` — list, get, create, comment, status, assignee, section, GitHub link; reaches this section through `IIssueTriage`, passing an `IssueViewer` built from the key owner's own claims, so the service applies the same handle/reporter rule it applies to a browsing session) |
| `IssuesTool` (MCP `issues`, `issue`, `issue_update`) | Class | `[Authorize]` (authenticated) | No check of its own: every call passes an `IssueViewer` built from the caller's claims to `IIssueTriage`, which lets a reporter read and comment on their own issue and only a handler change it |

## Resource-Based Authorization Handler

| Handler | Requirement | Resource | Path |
|---|---|---|---|
| `IssuesAuthorizationHandler` | `IssuesOperationRequirement` (`Handle`) | `IssueDetail` | `Authorization/IssuesAuthorizationHandler.cs` (registered in `Section.cs`) |

The table above covers mutating endpoints. `GET /Issues/{id}` is viewer-scoped too, but the
handler above doesn't gate it — `IssuesService` does: out of the viewer's reach reads as gone,
`GetIssueByIdAsync` returns null, and everything else throws the same "not found" a deleted
issue throws. An id is not an oracle for issues outside the caller's queue.
