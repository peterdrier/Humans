# Code Analysis

## Roslyn Analyzers (Build-time)

Runs during `dotnet build`:
- **Meziantou.Analyzer** (MA0xxx) - Code quality
- **Roslynator.Analyzers** (RCS0xxx) - C# analysis
- **Microsoft.VisualStudio.Threading.Analyzers** - Async/threading
- **Chaff** (SLOPxxxx) - Slop rules, at warning (never error); debt-sweep and section doctors burn them down, verifying each first
- **Humans.Analyzers** (HUMxxxx) - In-repo architecture rules ([catalogue + pattern](#humansanalyzers-build-time-architecture-rules))

<!-- freshness:auto id="suppressions" prompt-file="docs/maintenance/freshness-sweep/prompts/suppressions.md" -->

**Common suppressions in `Directory.Build.props`:**
- `CS1591` - Missing XML comment for publicly visible type or member
- `MA0048` - File name must match type name
- `MA0016` - Prefer using collection abstraction instead of implementation
- `MA0051` - Method is too long
- `MA0004` - Use `ConfigureAwait(false)`: off repo-wide via `.editorconfig` (ASP.NET Core has no synchronization context to escape)
- `VSTHRD200` - Use "Async" suffix for async methods: off only under `src/**/Controllers/` (action names are routes), via `.editorconfig`
- `HUM_USER_DISPLAYNAME` - Legacy `User.DisplayName` seeded in test fixtures (account creation/merge/deletion, cached `UserInfo` fallback) — not render-path violations (test projects only, via `tests/Directory.Build.props`)

<!-- /freshness:auto -->

## Enforced C# syntax style

`.editorconfig` raises these to `warning`, so the build fails on them. One style, so every session writes and reads the same code:

| Rule | Style |
|---|---|
| `MA0007` | A multiline list ends with a comma |
| `IDE0300`–`IDE0305` | Collections are collection expressions: `[a, b]`, `[]`, `[.. items]` |
| `IDE0090` | `new()` where the declaration already names the type |
| `IDE0078` | Several comparisons of one value are one pattern: `x is A or B` |
| `IDE0057` | A slice is a range (`text[1..]`), not `Substring` |
| `IDE0290` | A constructor that only stores its parameters is a primary constructor |

Each has a fixer: `dotnet format style Humans.slnx --diagnostics <id> --severity warn` (`dotnet format analyzers` for `MA0007`). Migrations are `generated_code` and exempt.

## Test attribute policy: HumansFact / HumansTheory

Test projects ban xUnit's bare `[Fact]` and `[Theory]` via
`Microsoft.CodeAnalysis.BannedApiAnalyzers` and `tests/BannedSymbols.txt`
(rule `RS0030`). All test methods must use `[HumansFact]` / `[HumansTheory]`
from `Humans.Testing` (linked into every test project via
`tests/Directory.Build.props`).

Why:
- Default `Timeout = 30000` (30s) caps every test, sync or async, at
  xUnit v3's cooperative-cancellation level. Override per test with
  `[HumansFact(Timeout = N)]` or `[HumansTheory(Timeout = N)]` where `N > 0` — the setter rejects
  `Timeout = 0` (infinite) and negative values with `ArgumentException` at
  attribute construction, so a hung test cannot be created by accident.
- Process-level `--blame-hang-timeout 2m` in `.github/workflows/_unit-tests.yml`
  catches non-cooperative hangs that ignore the cancellation token.

`RS0030` suppressions in test code are forbidden — the Code Checks job
(`Forbid RS0030 suppressions in test code`) greps `tests/`
(excluding `tests/Humans.Testing/`) and fails the build if any are found.
The HumansFact/HumansTheory declarations themselves use a file-scoped
`#pragma warning disable RS0030` because they declare the project-approved
replacement; that is the only legitimate site.

To run a test that legitimately needs longer than 30s, set
`[HumansFact(Timeout = N)]` or `[HumansTheory(Timeout = N)]` with a higher `N`.

## Humans.Analyzers (Build-time Architecture Rules)

In-repo Roslyn analyzer project at `src/Humans.Analyzers/`. Replaces fragile
Mono.Cecil IL-scan tests for call-site architecture rules ("X may not call Y",
"only Z may write W"). See [nobodies-collective/Humans#695](https://github.com/nobodies-collective/Humans/issues/695) for the migration story.

### Catalogue

Rule    | Title | Severity
--------|-------|---------
HUM0001 | Reference to deleted email-identity-decoupling legacy member | Error
HUM0002 | Identity-derived User column written from Application or Web | Error
HUM0003 | UserManager.FindByEmailAsync / FindByNameAsync called from Application or Web | Error
HUM0005 | IUserEmailService.ReconcileOAuthIdentityAsync called from outside ExternalLoginService | Error
HUM0006 | IUserRepository.ApplyUserEmailReconcilePlanAsync called from outside approved user-email services | Error
HUM0007 | Concurrency-token metadata forbidden in live source | Error
HUM0008 | Controller constructor injects an application DbContext (any per-section context) | Error
HUM0009 | Class uses an application DbContext but does not implement IRepository | Error
HUM0010 | Reference to a symbol decorated with `[ExpiresOn(date)]` (escalates to Error on/after the date) | Warning
HUM0011 | Declaration decorated with `[ExpiresOn(date)]` is past its date (escalates to Error after the graceDays window) | Warning
HUM0014 | Controller injects a repository directly (must go through an application service) | Error
HUM0015 | Type decorated with `[SurfaceBudget(N)]` declares more than N public-instance methods | Error
HUM0016 | Type decorated with `[SurfaceBudget(N)]` declares fewer than N public-instance methods (slack — decrement budget) | Error
HUM0019 | Read of an Identity-derived User column (Email/NormalizedEmail/UserName/NormalizedUserName) from Application or Web | Warning
HUM0020 | Caching decorator references a repository directly instead of the keyed inner service | Error
HUM0025 | A DbSet table is referenced by more than one repository | Error
HUM0026 | IOrchestrator implementer injects an `I*Repository`, an application DbContext, or `IDbContextFactory<TContext>` for one | Error
HUM0027 | Type implements both IApplicationService and IOrchestrator (the role axis is exclusive) | Error
HUM0028 | Interface extends IInvalidator | Error
HUM0030 | Date/time format-string literal (custom `.ToString` format, interpolation format clause, or NodaTime `*Pattern.Create` literal) used outside the single sanctioned home `Humans.Base.Extensions.DateFormattingExtensions` | Error
HUM0031 | Controller method (action or private helper) exceeds the business-logic thresholds — statements > 40 or cyclomatic complexity > 15; thresholds are hardcoded in `ControllerBusinessLogicAnalyzer` and **fixed at 40/15** as a backstop, never ratcheted; controller intent below them is section-doctor's call | Error
HUM0033 | State-changing controller action (`[HttpPost]`/`[HttpPut]`/`[HttpDelete]`/`[HttpPatch]`) passes a request-scoped cancellation token (`HttpContext.RequestAborted` or the action's own `CancellationToken` parameter) to a method marked `[ExternalWrite]` — pass `CancellationToken.None` or start the work through `ICronRunNow` | Error
HUM0034 | Public type in a section outside `Contracts/` or `Jobs/` (`IRecurringJob` implementors and `*Job`-named jobs) that is not the `ISection` entry point, the `<Section>Resource` marker, an EF migration, or framework-required-public (view component, tag helper); also a public `I*Management` interface anywhere, `Contracts/` and `.Contracts` leaves included, so the internal management surface cannot be reached cross-section — makes "internal by default" load-bearing instead of convention-only | Error
HUM0035 | Repository interface or implementation declared under a section `Contracts/` folder | Error
HUM0036 | View component invoked by its string name (`IViewComponentHelper.InvokeAsync(string, …)`, the `InvokeAsync(helper, string)` extension, `Controller.ViewComponent(string, …)`, `ViewComponentResult.ViewComponentName`) — invoke by `Type` (design-rules.md, *Section contributions to the Shell*). Analyzes Razor-generated code; skips unmapped `<vc:>` tag-helper internals, reports hand-written `.cshtml` sites at their line | Error
HUM0037 | EF infrastructure (including derived contexts) or `IQueryable` used under a `Contracts/` folder or in a `.Contracts` leaf; Identity user models remain allowed | Error
HUM0038 | Read path writes: a controller action that answers GET (`[HttpGet]`/`[HttpHead]`, or no verb attribute) or a view component's `Invoke`/`InvokeAsync` calls a member of an `I*Write` interface or a method marked `[ExternalWrite]` — move the write behind a state-changing action. Mutating `I*Service`/`I*Management` members carry no mechanical signal and stay with section-doctor's controller-intent lens | Error
HUM0039 | `User` / `UserEmail` named outside Humans.Base and the Users section. Both EF entities sit in Base only so Base has no project reference; everyone else reads `UserInfo` / `IUserService` and signs in through `IUserSignInService` | Error
HUM0041 | A view writes `UserInfo.BurnerName` as plain text instead of rendering the person with `<vc:human>` (memory/architecture/burnername-is-the-display-name.md). Analyzes Razor-generated code mapped to a `.cshtml` line; sorting or comparing by the name is allowed. The link half of the rule is in the type: `HumanLink` has no plain "none", only `InsideControl` and `Kiosk` | Error
HUM0042 | Method name has more than six words (not counting `Async`) or contains "And" (design-rules.md, *Naming*). Overrides, interface implementations and controller actions are exempt. Names older than the rule are listed in the project's `NameBaseline.txt` | Error
HUM0043 | Test name is not `Method_Result` / `Method_Condition_Result`: a lowercase sentence, more than three parts, more than ten words, or "And" after the first part. Same `NameBaseline.txt` | Error
HUM0044 | `NameBaseline.txt` lists a method that is gone or no longer breaks HUM0042 / HUM0043 — delete the line; the list only shrinks | Error
HUM0045 | `string.Format` over a localized string (`LocalizedString` or its `.Value`). Pass the arguments to the indexer, `localizer[key, args]`, which already formats with the current culture. Analyzes Razor-generated code mapped to a `.cshtml` line | Error
HUM0046 | A hand-written type is declared in more than one file. `partial` is for generated code only; generated halves (`.g.cs`, `.Designer.cs`, `<auto-generated>`) don't count. Runs on tests too (category `Humans.Structure`). See `memory/architecture/one-service-class-no-helpers.md` | Error
HUM0047 | A view writes a `decimal`, `double`, `float` or date/time value (BCL or NodaTime, nullable too) straight into an HTML attribute, where it formats in the member's culture (`60,5` under es). Runs on Razor-generated code mapped to a `.cshtml` line. Format it explicitly: `CultureInfo.InvariantCulture` for values a browser or script reads, a date or currency helper for text people read. See `memory/code/machine-text-is-invariant.md` | Error
HUM0048 | A field, property, parameter or return type is `DateTime`, `DateTimeOffset`, `DateOnly` or `TimeOnly` (also inside a generic or array). Use NodaTime. Allowed: locals, members implementing or overriding a library member outside Humans, and expression-bodied members converting to or from NodaTime. No baseline. See `memory/code/nodatime-for-dates.md` | Error
HUM0049 | Edge code (controller, view component, view, MCP tool) passes a service the actor: a `Guid` named like `actorUserId`, `viewerId`, `adminUserId`, `…ByUserId`, or a `ClaimsPrincipal`. The service reads the caller from `ICurrentUserContext`. Debt is listed in the project's `CallerBaseline.txt` | Error
HUM0050 | Edge code calls an internal contract: an interface or method marked `[InternalContract]`, or a fanout (`IFanout`) interface. Debt in `CallerBaseline.txt` | Error
HUM0051 | An `IApplicationService` or `IOrchestrator` injects `IAuthorizationService`. Debt in `CallerBaseline.txt` | Error
HUM0052 | A type outside the off-request runner allow-list in `CallerContextAnalyzer` takes `ISystemCallerScope` | Error
HUM0053 | `CallerBaseline.txt` lists debt that is gone: delete the line; the list only shrinks | Error
HUM0054 | A type outside the allow-list in `CallerContextAnalyzer` takes `IPermissionLookup` (what another person holds). Check the caller with `IPermissionService` instead. Debt in `CallerBaseline.txt` | Error
HUM0055 | A view uses a Bootstrap Icons class (`bi bi-*`). Only Font Awesome 7 is loaded, so the icon renders as nothing. Reads the `.cshtml` text, which the Razor SDK passes to the compilation as an additional file | Error
HUM0056 | A view calls `Markdig.Markdown.ToHtml` or constructs `HtmlSanitizer` instead of rendering through `@Html.SanitizedMarkdown(...)`. Analyzes Razor-generated code mapped to a `.cshtml` line | Error
HUM0057 | `<`, `>`, `<=` or `>=` on an enum inside a lambda converted to an expression tree. Enums are stored as their member names, so SQL compares strings, not order. Match an explicit list instead: `allowed.Contains(x.Status)` | Error
HUM0058 | Screen rule R76: hand-picked styling in a view: `style=` (a `--custom-property`, or a `width`/`height` that is a Razor value, excepted; in markup built in a C# string, single-quote the attribute so the check can read it), `fs-*`, `fa-2x` and up (a message page's big icon is `<page-hero icon>`), `display-*` off a heading, a hard colour (`text-white`, `bg-dark`, `bg-white`, `bg-light`, `text-bg-*`, `*-subtle`), a hex colour declared in a view's `<style>` | Info
HUM0059 | Screen rule R59: a badge in a toned colour (`bg-success`, `text-bg-warning`, …) instead of `<status-badge>`. `bg-secondary` and `bg-light` are the plain badge, right for a count or category. A count that asks for action may be amber (`badge bg-warning text-dark`), or red (`badge bg-danger`) when it reports a failure or something urgent; either holds one Razor value whose name ends in `Count`, bare or as a localizer's argument (`@Model.PendingCount`, `@Localizer["X", Model.PendingCount]`), words around it allowed | Info
HUM0060 | Screen rule R53: a hand-written `<table>`. Not a list of rows: a matrix (its `<thead>` loops), a table nested in a table or holding one, a table with `rowspan`, and a table with `@* screen-rules: hand-written table (why) *@` directly above it (a reason is required) | Info
HUM0061 | Screen rule R11: a bare `<h1>` instead of `<page-header>`, or `<page-hero>` on a landing or message page. A tab hub's `visually-hidden` one is fine | Info
HUM0062 | Screen rule R19: a hand-rolled breadcrumb (`class="breadcrumb"`) outside the Breadcrumb component | Info
HUM0063 | Screen rule R35: a field marked by an asterisk alone (`<span class="text-danger">*</span>`) | Info
HUM0064 | Screen rule R45: an `alert alert-*` element with no `role` | Info
HUM0065 | Screen rule R47: a `TableModel.For(...)` builder never given `.Empty(...)`. Fixed rows, and a table inside an `if` testing the same rows' `Count`/`Any`, are fine. Razor-generated code mapped to a `.cshtml` line | Info
HUM0066 | Screen rule R49: `data-confirm` on a control inside a `<form>` that has its own. `site.js` asks only the form's question, so the control's is never shown, and a control that does not submit the form asks nothing | Info
HUM0067 | Screen rule R69: "successfully", "please", "oops" or "sorry" in a neutral `.resx` value. `*_Email_*` keys are emails, not screens | Info
HUM0068 | Screen rule R72: a number formatted with the currency specifier (`ToString("C")`, `{x:C2}`) instead of `ToEuro()` | Info
HUM0069 | Screen rule R82: an `<img>` with no `alt`; a `<button>` or `a.btn` holding only an icon, or nothing, with no `aria-label` or `title` | Info
HUM0070 | Screen rule R86: an inline event handler attribute (`onclick=` and the like) | Info
HUM0071 | Screen rule R87: a boolean attribute (`disabled`, `checked`, …) given a string that renders it either way (`c ? "x" : ""`, `flag.ToString()`). A bool is safe: Razor drops the attribute for `false` | Info
HUM0072 | `TempData` is written with the `SuccessMessage`, `ErrorMessage` or `InfoMessage` key outside `HumansControllerBase`. Set the banner with `SetSuccess` / `SetError` / `SetInfo` | Error
HUM0073 | A namespace has a segment named `System` below its root (`Humans.X.Configurations.System`). It shadows the BCL for every sibling: `System.Linq` there resolves to the inner namespace first. Name the folder `SystemSettings`, `Platform` or `Infra` | Error
HUM0074 | In a `HumansControllerBase` controller, the nullable `GetCurrentUserId()` is read outside an `[AllowAnonymous]` action or controller. Behind `[Authorize]` the id is never missing: read `CurrentUserId`, which has no null case to guard. `ApiControllerBase` endpoints are out of scope | Error
HUM0075 | A declared permission key (`new Permission(key, …)`) is not `<Noun>.<Verb>` with the verb `View`, `Manage` or `Admin`. Every key sits on the one verb ladder the permission engine applies (`Manage` includes `View` on the same noun); rename the key, or check the action under an existing one | Error

> The next free id is **HUM0076** (0004, 0012-0013, 0017-0018, 0021, 0022-0023, 0024, 0029, 0032, 0040 unused — all retired, not reassigned: 0004 with the `Profile.IsSuspended` column drop in #1217, 0012-0013 with the section split — both asserted a `Humans.Application.*` namespace layout the section assemblies replaced, 0017-0018 in nobodies-collective/Humans#1064 — the assembly boundary makes a cross-section repository injection a compile error, and with `[Section]` gone there is no "cannot determine the section" state left to report, 0022-0023 subsumed by the universal HUM0025, 0021/0024 in #1278, 0040 (HUM0039's stale-baseline check) once HUM0039's baseline emptied, 0032 with the retired read/write interface split — a section's `Contracts` are now its whole public face, so HUM0034 and HUM0037 carry the boundary and the only name key is HUM0034's `I*Management` check (see `memory/architecture/section-public-contract.md`), 0029 once `Humans.Application` declared no `I*Read` interface at all — its assembly gate made it analyze zero types, and `.Contracts` leaves cannot name EF types — the EF `User : IdentityUser<Guid>` entity lives in `Humans.Base` — with HUM0037 enforcing the EF infrastructure boundary while permitting that Identity model; HUM0037 also enforces the former `IQueryable` gap tracked by nobodies-collective/Humans#1040). Always confirm against `AnalyzerReleases.Unshipped.md` before assigning a new id.

Authoritative declaration: `src/Humans.Analyzers/AnalyzerReleases.Unshipped.md`
(plus `AnalyzerReleases.Shipped.md` once we cut a 1.0).

**The section rules live in one analyzer.** HUM0034, HUM0035, HUM0008, HUM0009,
HUM0025 and HUM0020 are all registered by
`src/Humans.Analyzers/SectionRulesAnalyzer.cs`, with one file per rule under
`Internal/Rules/`. Its class comment is the list — read that before grepping for
a rule id. A section is any assembly declaring `<AssemblyName>.Section : ISection`,
and its name is the assembly name minus the `Humans.` prefix (`Humans.Store` and
`Humans.Store.Contracts` are both section Store).

**"Application DbContext"** (HUM0008 / HUM0009 / HUM0025 / HUM0026) is matched
**structurally** by `Internal/SectionDbContexts.cs`: any class whose base chain
reaches `Microsoft.EntityFrameworkCore.DbContext`. That means every
`<Section>DbContext` (`UsersDbContext` included). Neither namespace nor assembly is pinned, so moving the
contexts cannot silently switch these rules off; production-only scoping comes
from the build (see *How it ships*), not from where the context lives.

### Screen rules (HUM0058-HUM0071)

The checks a machine can make for [`docs/design/screen-rules.md`](../design/screen-rules.md), named in each message
("Screen rule R76: …"). They are **suggestions** (Info): the IDE shows them, `dotnet build` does not, and the build
never fails on them. Old screens are debt the section doctor burns down, one section a run
([`threads/screen-rules.md`](../maintenance/section-doctor/threads/screen-rules.md)); on 2027-01-22 they become
warnings and what is left gets fixed ([peterdrier/Humans#3092](https://github.com/peterdrier/Humans/issues/3092)).
R85 (Bootstrap Icons) is HUM0055, already an error.

- **Two analyzers.** `ScreenRulesAnalyzer` reads the `.cshtml` text (the Razor SDK passes every view as an additional
  file) and the neutral `.resx` files (`src/Directory.Build.props` adds them). `ScreenRulesCodeAnalyzer` needs types,
  so it reads Razor-generated code mapped back to the view line (R47, R87) and all C# (R72).
- **See them as warnings** for the whole solution or one project:

  ```bash
  dotnet build Humans.slnx -v quiet -p:ScreenRulesAsWarnings=true
  dotnet build src/Sections/Humans.Teams/Humans.Teams.csproj -v quiet -p:ScreenRulesAsWarnings=true
  ```

  The switch adds `src/ScreenRulesAsWarnings.globalconfig` (one line per id) and lists the ids in
  `WarningsNotAsErrors`, so the build lists them and still passes. A project's own views and resx report under it,
  beside those of every project it references. A project already built prints nothing: add `--no-incremental`.
- **Exempt a view** that shows a bad example on purpose (the screen-rules guide under
  `src/Sections/Humans.Debug/Views/ScreenRules/`) or that is not an app screen (a print document outside the
  layout): put `@* screen-rules: exempt (why) *@` in it. The whole file is skipped. The only narrower marker is
  R53's: `@* screen-rules: hand-written table (why) *@` directly above one `<table>` that a page script rewrites row
  by row or that opens a panel under a row; it passes that table for R53 and nothing else. No other allowlist, no
  baseline.
- **Out of scope by construction:** email bodies are C# (`BrandedEmailTemplate`), not views; `*_Email_*` resx keys
  are skipped by R69. The widget gallery and colour palette stay in scope: they show what to copy.

### How it ships

`src/Directory.Build.props` adds a `ProjectReference` with
`OutputItemType="Analyzer"` and `ReferenceOutputAssembly="false"` to every
project under `src/` except the analyzer itself. The analyzer compiles to
`netstandard2.0` and binds to the `Microsoft.CodeAnalysis.CSharp` version pinned in
`Directory.Packages.props`, held deliberately low: a compiler older than that
version refuses to load the analyzer (CS9057).

`tests/Directory.Build.props` attaches the same assembly to the test projects for the
naming rules (HUM0042-HUM0044, category `Humans.Naming`) and the structure rule (HUM0046,
category `Humans.Structure`). Every other rule is
category `Humans.Architecture`, which the root `.editorconfig` switches off under
`tests/`, so a new architecture rule stays production-only without touching the build.
Analyzer tests instantiate analyzers directly via `AnalyzerTestHarness` and feed them
synthetic compilations.

### When to write an analyzer vs. a test

| Pattern shape | Tool | Why |
|---|---|---|
| "X may not call Y" / "only X may call Y" / "must not write to property" | **Analyzer** | Fires in-editor + at build with a precise source location. The compiler's semantic model handles inheritance, generics, async lowering. |
| "no new violations from here, baseline absorbs the existing N" | **Analyzer** with a per-project baseline file | The hard rules put baselines in analyzers, not tests. `NameLengthAnalyzer` is the file-baseline pattern: an `AdditionalFiles` list per project, and a stale line is itself an error so the list only shrinks. The ratchet tests that predate this are debt, not a pattern. |
| "this symbol must exist" / "this interface must implement that marker" | **Reflection test** | Analyzers fire on present code, not absent code. |
| "in this folder, no calls of shape X" / "section ownership comes from directory layout" | **Filesystem-aware ratchet test** | Analyzers see compilations, not folders. |
| EF migration-file checks (no `Drop*` in `Up()`) | **Ratchet test** | Migration files are EF-generated; an analyzer would fire on legitimate ops. |

The ratchet rules under `tests/Humans.Web.Tests/Architecture/Rules/` (they moved
there when `Humans.Application.Tests` was dissolved into per-section test projects)
and the boundary scans in
`ServiceBoundaryArchitectureTests.cs` all fall into
"ratchet" / "marker" / "filesystem-aware" buckets — they stay as tests.

### Writing a new analyzer

Cost ≈ 50 lines for the analyzer + 30 for the tests once the project exists.

1. If it is a section rule, add `src/Humans.Analyzers/Internal/Rules/<Name>Rule.cs`
   and register it in `SectionRulesAnalyzer`. Otherwise a new
   `src/Humans.Analyzers/<Name>Analyzer.cs` deriving from `DiagnosticAnalyzer`.
   Use the next free `HUM00xx` id.
2. Don't gate on the assembly name — `src/Directory.Build.props` already scopes
   the analyzers to `src/`. Gate on `AssemblyScope.IsSection` only if the rule is
   genuinely section-only.
3. Register on the smallest set of operation kinds that fits the rule
   (`OperationKind.Invocation`, `OperationKind.PropertyReference`,
   `OperationKind.SimpleAssignment`). Match by symbol metadata names from
   `Internal/SymbolExtensions.cs` — avoid string-comparing `Operation.Syntax`.
4. Add the rule entry to `AnalyzerReleases.Unshipped.md`.
5. Add a test file under `tests/Humans.Analyzers.Tests/` with at least one
   positive and one negative case. Use `AnalyzerTestHarness.RunAsync` with the
   target assembly name to exercise the scope guard.
6. Run `dotnet build Humans.slnx -v quiet` — the new rule fires solution-wide
   from the next compile.

### Worked example: "only X may call Y"

`EmailMutationPathsAnalyzer.cs` is the smallest one with a caller allowlist:

- Pin both the *callee* (full interface + method name) and the *allowed caller*
  (top-level containing type via `ISymbol.ContainingTopLevelType()`).
- Forbid everywhere the analyzer runs; every call site is checked. The two
  allowlisted callers are admitted by the type-name guard, not by scope.
- One diagnostic per forbidden site, with the rule's `memory/architecture/*.md`
  atom named in the message so a confused reader has somewhere to start.

### History / context

The first analyzer (`UserEmailLegacyFieldAnalyzer`) and the project scaffold
shipped together in the migration of four IL-scan tests + the email-mutation
pin. Pre-migration these rules ran via Mono.Cecil IL walks in
`tests/Humans.Application.Tests/Architecture/`. The fragility — silent misses
on expression trees + reflection + dynamic dispatch, codegen-evolution risk on
`async`/`ValueTask` lowering, test-time-only feedback — is documented on
[issue 695](https://github.com/nobodies-collective/Humans/issues/695).

## ReSharper InspectCode (CLI)

Full analysis using the existing `Humans.slnx.DotSettings`, against a built solution:

```bash
dotnet tool install -g JetBrains.ReSharper.GlobalTools   # once
dotnet build Humans.slnx -v quiet
jb inspectcode Humans.slnx --no-build --severity=WARNING -f=Sarif -o=insp.sarif
```

**Severity:** HINT, SUGGESTION, WARNING, ERROR
**Format (`-f`):** Sarif (default), Xml, Html, Text

Name the output `insp.*` (sarif, json and xml are gitignored).
