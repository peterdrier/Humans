# Plan: services read the caller, nobody passes user ids

> **Historical proposal · checked 2026-12-12.** Implementation has begun. See [design rules](../architecture/design-rules.md) and the [caller analyzer](../../src/Humans.Analyzers/CallerContextAnalyzer.cs). Outstanding baseline entries still need assessment. Check current scope before acting on a task.

Status: revision 4, 2026-12-08. Reviewed twice by Gemini 4 Neon (revision 2: "sound with changes"); this
revision folds that in and is simplified by Peter's decisions in section 5. Nothing is built.

Facts in section 2 were read in the code by the author unless marked *(reviewer)*: the reviewer cited file
and line and the author did not re-read it.

## 1. Goal

Stop passing user ids around. A service works out who is calling from the authenticated request, checks
permission itself, and returns the caller's version of the data. No service interface takes "who is acting"
as a parameter, so no caller — a controller, the Backdoor REST API, an MCP tool — can claim to be someone
else.

What it unlocks: search that returns what the caller may see (admins find people, members see less) instead
of only the public surface.

## 2. What the code does today (read, not run)

**Actor ids are parameters almost everywhere.**
- Regex for actor-named `Guid` parameters: about 1,040 occurrences in 215 files under `src/`. It counts
  interface, implementation and caching decorator separately and misses plain `Guid userId` used as the
  actor. An order of magnitude, not a count.
- Some service interfaces take a `ClaimsPrincipal` actor (`BackdoorApiKeyService`,
  `BackdoorConnectionService`).
- Heaviest interfaces: `IWorkgroupService` (38), `IAssemblyVoteService` (19), `IBudgetManagement` (17),
  `ITeamManagementService` (15), `IExpenseReportManagement` (14), `ITaskService` (13).
- Demo stories and seeders act as other people by passing their ids, for example
  `TasksDemoStory.cs:104` *(reviewer)*.

**An ambient seam already exists, barely used.**
- `Humans.Auth/Contracts/ICurrentUserContext.cs`: `Guid? UserId { get; }`, implemented by
  `Humans.Web/Authorization/HttpCurrentUserContext.cs` from the raw id claim, registered scoped.
- Two consumers: `AdminAuthorizationService` and the Teams search contribution.

**All three ways in produce the same principal.**
- Browser cookie: ASP.NET authentication middleware.
- Backdoor REST with an API key: `BackdoorApiKeyAuthFilter` sets `HttpContext.User` (line 36) *after* it has
  called `AdmitsAsync` (line 30). Its controllers are `[AllowAnonymous]` on purpose: that keeps the Shell's
  HTML-redirecting onboarding filters away from a JSON caller.
- MCP (key or "Sign in with Humans" token): endpoint policy in `Humans.Backdoor/Section.cs:188`; stateless,
  one HTTP request per tool call.
- `BackdoorScope` is an admission rule per endpoint or tool, evaluated against the owner's own roles and
  permissions.

**Permissions.**
- `IPermissionService.HasAsync(Guid userId, string key, Owner owner)` and `GetOwnersAsync(Guid userId, key)`.
  Nothing stored, no caching decorator. 26 call sites in 9 sections *(reviewer)*.
- `PermissionService` is scoped. It also implements `IPermissionOverviewService` and so injects
  `IEnumerable<IEntityNameContributor>` beside owner kinds, sources and `ISystemRoleService`.
- `TeamService.cs:2244`, `ShiftManagementService.cs:35` and Google's `TeamResourceService` resolve
  `IPermissionService` lazily through `IServiceProvider`, with comments saying an eager one would close a DI
  cycle. The second review traced the constructors and found no cycle left: the four singletons the engine
  injects take only `IServiceScopeFactory` (confirmed for `CachingTeamService.cs:26-29`). The comments look
  stale. Step 4 settles it by experiment.
- `BackdoorApiKeyService` and `BackdoorConnectionService` inject `IAuthorizationService` today.

**Caches.**
- `TrackedCache.EnsureWarmedAsync` (`Humans.Base/Caching/TrackedCache.cs:266-315`) reloads the whole dataset
  on whichever request arrives after a write clears it, under one lock.
- Caching decorators are singletons taking only `IServiceScopeFactory`; design-rules says a decorator "talks
  only to its inner" and holds no business logic.
- Search logic nonetheless lives in decorators: the inner `TeamService.SearchAsync` throws
  `NotSupportedException` (`TeamService.cs:55-62`).
- `ITeamService.GetTeamsAsync` has 73 call sites: 46 in services and jobs (39 in other sections), 27 in edge
  code *(reviewer)*.

**Work with no signed-in person.**
- Cron: `CronRunner`. "Run now" starts the job with `Task.Run` from the admin's request (`CronRunner.cs:42`).
- Hangfire: recurring jobs not yet moved to Cron, plus ad-hoc jobs from about seven places. No server filter.
- `Task.Run` runners: `PleoBookingState.cs:34`. The two Stripe start-up services call only vendor SDKs
  *(reviewer)*.
- Hosted services: cache warmups, gauges. One health check calls services *(reviewer)*.
- Four `[AllowAnonymous]` webhook controllers that change state: Store Stripe, BoxOffice Stripe, HiEvents,
  Pretix.
- Token routes that act for a person with no principal: iCal feed, guest account links, unsubscribe
  *(reviewer)*.
- One SignalR hub (CityPlanning), over a long-lived connection *(reviewer)*.

**Sections call each other's public contracts mid-request.**
- `TeamService.cs:2237` calls `ISystemTeamSync.SyncMembershipForUserAsync` during a member's or coordinator's
  request; it in turn calls `IGoogleSyncWrite` and audits under a job name *(reviewer for the last two)*.
- `ConsentService.cs:431` reads every team to work out which legal documents a person must sign. Also
  `ContactFieldService.cs:174`, `BudgetService.cs:647`, `UserEmailService.cs:437`,
  `TicketQueryService.cs:254,286` *(reviewer)*.

**Audit.** `IAuditLogService` has an `actorUserId` overload and a `jobName` overload; about 409 calls.

**Search.** `SearchCategory.SearchAsync` is documented as "only the section's public surface". Five
contributors: Camps, Events, Shifts, Teams, Users.

## 3. The rules this changes

`docs/architecture/design-rules.md`, "Authorization" (lines 230-247): services are auth-free; "do not push
authorization into services"; two earlier attempts crashed DI validation on
`Service → SystemRoleService → IAuthorizationService → Handler → Service`; "do not reopen this without
changing this section first". Its premise, "one UI, no public API", is no longer true.

The caching rules stay as they are: this design puts nothing caller-aware in a decorator.

## 4. Design

**One principle: an interface is either edge-facing or internal.**
- *Edge-facing* interfaces are what controllers, view components, the Backdoor API and MCP tools call. They
  never take an actor, read the caller from the context, check permission, and return the caller's view.
- *Internal* contracts are what sections call on each other, what feeds caches and the permission engine, and
  what seeders use. They trust the calling section, which has already checked, and never look at the caller.
  Edge code cannot call them (analyzer).

This one rule covers whole-dataset reads, system cascades such as system-team sync, `IOwnerKind` and
`IPermissionSource`, GDPR contributors and demo seeding.

**Caller context, in Base.** A singleton that reads `IHttpContextAccessor` and an `AsyncLocal` and injects no
service.

```csharp
namespace Humans.Base.Authorization;

public interface ICurrentUserContext
{
    /// The signed-in person, else null.
    Guid? UserId { get; }

    /// The job, start-up task or verified webhook when running as a system caller, else null.
    string? SystemName { get; }

    /// The signed-in person, or AccessDeniedException when there is none.
    Guid RequireUserId();
}

/// Entered only by the listed off-request runners. A person's identity can never be installed from code.
public interface ISystemCallerScope
{
    IDisposable Enter(string name);
}
```

- A person's identity comes only from ASP.NET authentication. There is no `RunAs(userId)`.
- No caller means deny.
- The analyzer allow-list is the guard on `ISystemCallerScope`. It does not throw when a cookie is present: a
  verified webhook that happens to carry a browser cookie must still run.
- A runner suppresses execution-context flow at the point it spawns the task, so a job never inherits the
  request that started it. Cron's "Run now" runs exactly as a scheduled run does, as the system; the admin
  who pressed it is recorded in an audit entry, as data.
- A token route passes the token itself to the owning service, which validates it and acts for that subject.
  No subject id crosses the interface.
- `AccessDeniedException` in Base, mapped three ways: the 403 page for MVC, a JSON 403 for the API, a
  protocol error for MCP.

**Caller-shaped reads live in a thin scoped service over the decorator.** The cache knows nothing about
callers, so the check sits in front of it and runs on every read, hit or miss. It cannot sit inside the
decorator: the decorator is a singleton shared by every request while `IPermissionService` is per-request,
and the engine reads its owner tree from that same decorator. `TeamPageService` is this shape today. Raw
search over the snapshot stays in the decorator; the thin service filters the hits.

**Whole-dataset reads keep their names.** `ITeamService.GetTeamsAsync()` keeps returning every team. A new
method returns the caller's view; an analyzer moves edge callers onto it. Service and job callers are
untouched.

**Permissions.**

```csharp
public interface IPermissionService : IOrchestrator
{
    IReadOnlyList<Permission> Permissions { get; }
    Task<bool> HasAsync(string key, Owner owner, CancellationToken ct = default);
    Task<IReadOnlyList<Owner>> GetOwnersAsync(string key, CancellationToken ct = default);
    Task RequireAsync(string key, Owner owner, CancellationToken ct = default); // throws AccessDeniedException
}

/// About another person: a read, not an authorization decision. Internal contract.
public interface IPermissionLookup : IOrchestrator
{
    Task<bool> HoldsAsync(Guid userId, string key, Owner owner, CancellationToken ct = default);
    Task<IReadOnlyList<Owner>> GetOwnersOfAsync(Guid userId, string key, CancellationToken ct = default);
}
```

- By-id consumers: the `/Permissions/Admin` overview and `BackdoorApiKeyService`.
- The overview moves to its own class so the engine stops injecting `IEntityNameContributor`.
- A cache load never calls `IPermissionService`: it would re-enter the cache while it holds its lock.
- Services never inject `IAuthorizationService`; handlers may call services.

**Audit.** One overload with no actor parameter: the caller's `UserId`, else `SystemName`. A cascade keeps
its job-name attribution. Anonymous audited actions need a defined actor before this step starts.

**Analyzers, with a baseline file that only shrinks:**
- An actor-named `Guid` or a `ClaimsPrincipal` parameter on an edge-facing interface.
- Edge code calling an internal contract.
- `IAuthorizationService` injected into a service.
- `ISystemCallerScope` or `IPermissionLookup` injected outside its allow-list.

## 5. Decisions (Peter, 2026-12-08)

1. **Lists.** Existing whole-dataset reads keep returning everything; the caller's view is a new method.
2. **Controller checks.** The rule lives once, in the service, as a throwing `Require…` and a non-throwing
   `Can…` for views. Route-level `[Authorize(Policy = …)]` stays as a cheap gate; resource handlers shrink to
   adapters that call `Can…`.
3. **Jobs.** The system is the user: a system caller may do everything and is named in the audit trail.
4. **Account state is out of scope.** The context reports who is signed in and nothing about their account
   state. What a not-yet-active account can reach stays governed by the screens and filters that govern it
   today; services restrict it no more than any other signed-in person.

## 6. Steps, one PR each

| # | Step | Done when |
|---|---|---|
| 0 | Rewrite design-rules "Authorization" around the edge-facing / internal principle. Peter approves the wording. | Merged, docs only |
| 1 | Caller context in Base; `ISystemCallerScope`; `AccessDeniedException` and its three mappings; a fake in `tests/Humans.Testing`. No call site changes. | Tests for cookie, API key, MCP token, anonymous, system |
| 2 | Off-request entry points enter a system scope and suppress context flow where they spawn: Cron, a Hangfire server filter, `PleoBookingState`, hosted services, webhooks, the health check. | A test per entry point; "Run now" does not carry the admin. Built: Cron, Pleo and SEPA booking runners, gauges, four webhooks, `/health`. Hangfire is gone; cache loads move with step 9 |
| 3 | `BackdoorApiKeyAuthFilter` installs the principal before it calls `AdmitsAsync`. Controllers stay `[AllowAnonymous]`. | Scope gate reads the installed principal |
| 4 | Remove the three lazy `IPermissionService` resolutions; move the overview to its own class. | App boots with DI validation and eager injection; if it does not, the error names the real cycle |
| 5 | The analyzers and the baseline file. | Baseline lists today's debt; a new violation fails the build. Built as HUM0049-HUM0053 with a `CallerBaseline.txt` per project, like `NameBaseline.txt`; the `IPermissionLookup` allow-list comes with step 6, which creates it |
| 6 | Permissions: new signatures, `IPermissionLookup`, move the 26 call sites. | `PermissionServiceTests` passes, plus anonymous and system cases. Built: caller-shaped where the id was the signed-in person in the same request; services that are handed a user id read through `IPermissionLookup`, listed as HUM0054 debt until their section moves. `PermissionHandler` takes the lookup too, to keep its merged-account check; the caller-shaped checks resolve the surviving account the same way |
| 7 | Audit: the no-actor overload; sites move with their section. | Job entries still name the job. Built: `LogAsync` without an actor (with or without a target) reads the caller; no caller throws. No sites moved yet |
| 8 | Pilot on Tasks: no caching decorator, feeds nothing in Permissions, one cross-section contract, reached from MVC, Backdoor REST and MCP. Demo seeding moves to an internal seeding contract. | Deny-path test per method: anonymous, member, manager of another team, admin, system. Built: writes take no actor and check `Tasks.Manage` in the service (system and anonymous write nothing); the demo writes through `ITaskSeeding`; reads return the caller's view: the service asks Auth's per-person role cache for TasksAdmin, Board and Admin (Peter 2026-12-11). Auth caches active roles per user id, Permissions indexes holders per owner |
| 9 | Teams: the hard case. Caller-shaped reads in the thin service; token and cascade paths as designed. | Same tests; cache content is identical whoever triggers the reload. Built: writes take no actor and check `Teams.Manage` or `Teams.EarlyEntry` in the service; changing a role's management flag takes Teams Admin or Admin; the demo writes through `ITeamDemoWrites`, the Roles and merge cascades through the unchecked core; the caching decorator never reads the caller, so its content does not depend on who loads it; `TeamPageService` and send as team read the caller; Google's address provisioning checks the caller too, so `TeamsPermissions` moved to `Humans.Teams.Contracts`. Teams' `CallerBaseline.txt` is empty |
| 10 | Search returns the caller's view; five contributors. | Tests as member, coordinator, admin, anonymous. Built: people search gives Users Admin, Board and Admin the admin fields, as the admin human list does; Teams went with step 9; Camps, Shifts and Events wait on Peter (hidden camps and rotas for their admins?) |
| 11 | Remaining sections, one PR each, biggest first: Workgroups, Camps, Governance, Budget, Expenses, Tickets, Finance, Rideshare, then the rest. | Baseline shrinks in each PR. Built: Workgroups, Camps, Budget, Expenses, Tickets admin writes, Finance, Rideshare, Store (baselines empty), Users (baseline empty), Google (baseline empty), Backdoor (baseline empty), Shifts (baseline empty), Consent (baseline empty), Preapprovals (baseline empty), Email (baseline empty; the preview gallery is built in `IEmailPreviewManagement`, not the page; the outbox admin writes deny anonymous and system callers, but Email sits below Auth, so the Admin check stays on the route), Campaigns (baseline empty), City Planning and Containers together (baselines empty; the container GeoJSON export moved from City Planning into Containers so Containers can check its caller without a construction cycle), Surveys (baseline empty; one rule for every survey operation in `SurveysCaller`, the per-request viewer gone, and the response export refuses Board through the Backdoor API too, as on the page), Roles (baseline empty; create, edit, delete, assign and unassign read the signed-in member and deny system callers; remove, import and reassign keep their actor for Teams' cascades), Grants (baseline empty; `IGrantWrite` is an internal contract: the source checks its own caller and passes the actor), Settings (baseline empty; like Email it sits below Auth, so the writes refuse system and anonymous callers and the Admin check stays on the route), Issues (baseline empty; reads and writes take the caller and its roles from Auth's role cache instead of a viewer built from claims; Backdoor comments and patches are always the key owner's), Events (baseline empty; moderation, moderator edits and withdrawals, and the guide CSV check Events Admin or Admin in the service), MailerLite (baseline empty; import apply needs an Admin, audience sync an Admin or the scheduled job), Gate (baseline empty; decisions and undos check the gate terminal, Tickets Admin or Admin in the service), Calendar (baseline empty; event and occurrence writes read the signed-in caller and refuse system callers; occurrence cancel and override lost their user id too), Notifications (baseline empty; the inbox read and the meters read the signed-in caller, and each section's meter checks the viewer's roles in Auth's role cache instead of claims), LowIncome (baseline empty; `LowIncomeService` checks Admin before calling `IGrantWrite`), Agent, Cron and LLMs (baselines empty; settings saves, Run now and the default model need an Admin in the service), Guide (baseline empty; system roles come from Auth's role cache, not claims), Base (baseline empty; things-to-do contributors read the caller themselves), Onboarding (signup reject checks Consent Admin, Users Admin, Board or Admin in the service); Governance waits until after the 16 December GA |
| 12 | Cleanup: remove the `IAdminAuthorizationService` exception, the old audit overloads, the baseline file. | Baseline file gone. Built: `IAdminAuthorizationService` deleted (Teams asks the role cache itself). Left: the audit overloads (step 7 sites have not moved) and Governance's baseline, after the 16 December GA |

Steps 0, 1, 3 and 4 are independent and start together. 2, 5, 6 and 7 need step 1. Step 8 proves the
pattern, step 9 proves it on the worst section, and 10 and 11 can then run in parallel.

## 7. Known risks and gaps

- **`Guid userId` is ambiguous.** The analyzer catches actor-named parameters only; a plain `userId` that is
  really the actor needs a human read per section.
- **Tests.** Most service tests pass a `Guid` today and all need the fake caller.
- **Which interfaces are edge-facing** has to be decided per section; some, like `ISystemTeamSync`, are
  called from both a controller (`GoogleController.cs:85`, reviewer) and other sections.
- **Work queued from a request** runs later as a system caller. Attribution that matters travels as job data.
- **A structured refusal.** `BackdoorTasksController` answers with the list of teams it refused; a thrown
  `AccessDeniedException` loses that, so it keeps a `Can…` pre-check.
- **Not run.** Everything here comes from reading code. This revision has not been reviewed.
