<!-- freshness:triggers
  src/Humans.Web/Controllers/**
  src/Humans.Web/Views/**
  src/Humans.Web/Authorization/**
  src/Humans.Web/Hosting/**
  src/Humans.Web/Services/**
  src/Humans.Web/Data/**
  src/Humans.Web/Repositories/**
  src/Humans.Web/Migrations/**
  src/Humans.Base/**
  src/Sections/**
  tests/Humans.Testing/**
-->
<!-- freshness:flag-on-change
  Reviewer-facing reject rules (Razor booleans, authorization gaps, missing .Include, exception swallowing, cache invalidation, JSON serialization, migration integrity). Flag if any architectural pattern shift in src/** changes what reviewers must catch.
-->

# Code Review Rules

Hard rules for code review. Every item here is a **reject** — if any of these are violated, the review must flag it as CRITICAL regardless of context. These rules are passed verbatim to all reviewers (Claude, Codex, Gemini) via `/code-review`. The review process itself (tiers, security pass, output) and the review hard rules live in [`REVIEW.md`](../../REVIEW.md).

Rules are ordered by historical frequency — the patterns that have caused the most bugs in this codebase appear first.

## PR Scope

- **Review the full PR, not just the diff.** A PR review must include the PR description, existing review comments, inline comments, prior findings, and release context. Do not post an approval or release verdict until those have been read and reconciled.
- **Do not contradict unresolved credible findings without addressing them explicitly.** If an earlier review comment raises a real issue, either agree with it or explain precisely why it is not valid before approving the PR.

## Razor Boolean Attributes *(8+ historical fixes)*

- **Give a boolean attribute a `bool`, never a string.** HTML boolean attributes are on when *present*, whatever the value. Razor knows this for a `bool`: `disabled="@isLocked"` renders nothing when false or null and `disabled="disabled"` when true. A string is written as it is, so `disabled="@isLocked.ToString()"` renders `disabled="False"` and `disabled="@(isLocked ? "disabled" : "")"` renders `disabled=""`: both disable the element. A string that is `null` when off (`: null`) is also fine.
- **Same for `checked`, `selected`, `readonly`, `multiple`, `required`, `hidden`, `open`.** HUM0071 (screen rule R87) flags a ternary between two strings and a `bool` turned into text.

## Authorization Gaps *(8+ historical fixes)*

- **Every controller action that modifies data must carry an explicit policy (`[Authorize(Policy = …)]`) or a resource-based check.** Every endpoint is authenticated by default (fallback policy; `HumansControllerBase` and `ApiControllerBase` carry `[Authorize]`), so a POST/PUT/DELETE action with no policy is open to every signed-in account — a security hole unless that is the stated intent. `[AllowAnonymous]` on a mutating action is a reject without a stated reason. Don't rely on a controller-level policy alone if individual actions need different requirements.
- **Browser form POSTs require antiforgery validation.** For an external callback document the caller, independent request authentication, narrow exception and replay handling. Test invalid signatures and duplicate delivery. See `BoxOfficeStripeWebhookController` and its payment service. An anonymous attribute alone proves nothing.
- **Admin actions must check admin roles, not just `[Authorize]`.** Bare `[Authorize]` only checks authentication, not authorization. Actions in Admin/TeamAdmin/ShiftAdmin/CampAdmin controllers need role-based authorization.
- **Manual role checks in method bodies should be attributes — policy attributes.** Replace `if (!User.IsInRole("Admin"))` with `[Authorize(Policy = PolicyNames.AdminOnly)]` on the action. **Never `[Authorize(Roles = "...")]`**: raw role strings are forbidden by `design-rules.md`, *Authorization* and there are zero of them in `src/` — flagging a reviewer toward one would reintroduce the pattern. For a check that depends on the *resource* (this team, this camp, this expense report), the attribute is not enough: the service's `Require…` holds the check (`design-rules.md`, *Authorization*). Unmigrated code still calls the section's handler via `IAuthorizationService.AuthorizeAsync`; that is debt, not a pattern to copy.

## Missing .Include() *(6+ historical fixes)*

- **Every LINQ query that accesses a navigation property must `.Include()` it.** EF Core does not lazy-load. Accessing `entity.RelatedEntity.Property` without a prior `.Include(e => e.RelatedEntity)` returns null — no exception, just silent null data that causes downstream bugs.
- **Check `.ThenInclude()` for nested navigation.** If you access `entity.Parent.Children`, you need `.Include(e => e.Parent).ThenInclude(p => p.Children)`.
- **Projection (`Select`) does not need `.Include()`** — only materialize queries that access navigation properties on tracked entities.
- **This rule covers *aggregate-local* navigations only.** Cross-section navigation properties and their FK constraints were all deleted (nobodies-collective/Humans#996, #992), each peeled section maps only its own tables in its own `<Section>DbContext`, and a peeled section physically cannot map another section's entity, so a cross-section navigation has nothing to bind to. So the correct fix for "this code needs data from another section" is never a `.Include()` — it is the in-memory join through the owning section's `I{Section}Service` (`design-rules.md`, *No cross-domain joins*). **`HUM0024` is retired** (nobodies-collective/Humans#1278), and `Humans.Infrastructure` — the last shared host, holding `SystemDbContext` — no longer exists, so the residual case it described (a shared-project EF configuration mapping another section's entity) has nowhere left to occur. The rule survives only for a *section* context mapping a foreign entity, which is caught in review, not by the build. Flag it when you see one.

## Silent Exception Swallowing *(5+ historical fixes)*

- **Every `catch` block must log the exception.** Use `_logger.LogError(ex, "Failed to {action} for {context}")` with structured logging. A catch block with no logging, no re-throw, and no explanatory comment is a reject.
- **`catch (Exception)` without the variable is always a reject.** If you're catching, you must log — and you can't log without the exception variable.
- **Admin and operator actions don't catch unexpected failures.** A `catch (Exception)` that only logs, sets an error banner and redirects is a reject there: the global exception handler already logs the error and shows the error page. Catch only an exception the service throws on purpose for the admin to read. Member- and guest-facing actions keep their catch blocks.

## Joined Error Messages

- **A log, exception or user-facing failure message that joins causes with "or" is a reject** ("invalid or expired token", "not found or not allowed"). Each cause gets its own message; if the code can't tell them apart, it must be made to (result enum, refusal key per cause, failed-step variable). Exceptions: deliberate non-disclosure, an upstream that can't tell, and requirement text listing valid options. See [`one-cause-messages`](../../memory/code/one-cause-messages.md).

## Orphaned Pages *(5+ historical fixes)*

- Trace ordinary page actions to a form, link or JS call. For a callback or API, trace its external caller and test the protocol.
- Link new user pages from navigation. For a deliberately unlisted tool such as a Development guide, verify the documented direct route and access rules. Hiding a link never enforces access.

## Cache Invalidation *(5+ historical fixes)*

- **Every mutation (create/update/delete) must evict affected cache entries.** If a service caches a list or entity and another method modifies the underlying data, the cache key must be evicted in the same method. Stale cache = users see old data.
- **Cache eviction goes in the same service method as the mutation**, not in the controller or a separate call. The service owns the cache, so it owns the invalidation.
- **When adding a new cache key, grep for all mutations of the cached data** and add eviction to each one.
- **For a section with a `Caching<Section>Service` decorator**, the invalidation belongs on the decorator's write path — `Replace(key, value)` or `ReplaceAsync(key, ct)` after delegating to the inner service, not a bare `Invalidate(key)` on a warmed cache. Carve-outs, both per `design-rules.md`, *Section caching pattern* — do **not** reject either: bare `Invalidate(key)` is correct on a **lazy-per-key cache** (`warmOnStartup: false`, e.g. `CachingConsentService` — dropping the key is safe because the next read lazy-loads it), and it is correct for **tombstoning a row whose source has been confirmed deleted**, where `Replace` has no value to write. The rule bites only on a *warmed* cache, where removing without replacing breaks the all-rows invariant. Cross-section writes that stale another section's projection go through that section's service so its decorator evicts, never by touching the dict; a new `I<Section>InfoInvalidator` is a HUM0028 build error, and the family is at zero. See `design-rules.md`, *Section caching pattern*.

## Form Field Preservation *(4+ historical fixes)*

- **When validation fails and the form is re-displayed, all user input must be preserved.** This means repopulating ViewBag/ViewData items (dropdowns, lists) and returning the model with the submitted values. If the user fills 10 fields and one fails validation, they must not lose the other 9.
- **Dropdown/select lists must be repopulated before returning the view.** ViewBag items set in the GET action are not automatically available in the POST action — you must set them again before `return View(model)`.

## JSON Serialization *(4+ historical fixes)*

- **Never rename `[JsonPropertyName]` attributes or properties on serialized DTOs.** Renaming breaks deserialization of stored data. This includes any class with `[JsonPolymorphic]`, `[JsonDerivedType]`, `[JsonConstructor]`, or `[JsonInclude]` attributes.
- **New properties on serialized types must have `[JsonInclude]` if they have no public setter.** System.Text.Json skips properties without public setters unless explicitly included.

## Migration Integrity *(4+ historical fixes)*

- **Generated schema changes only.** Reject hand edits, manual SQL and ad hoc data fixes. Follow [database changes](database-changes.md) for a reviewed copy.
- Freeze on merge to `main`. Check the [whole-section exception](../../memory/architecture/removed-section-migrations.md) separately. For unmerged branch work remove only a branch tip. Use [`/ef-regen`](../../.claude/skills/ef-regen/SKILL.md) if main interleaved. Check the generated pair, snapshot and pre-commit migration review.

## EF Core Bool Sentinel *(3+ historical fixes)*

- **Never use `HasDefaultValue(false)` on boolean properties.** EF Core treats `false` as the sentinel value for bools. If you configure `HasDefaultValue(false)`, EF Core thinks an explicitly-set `false` is "unset" and sends the default instead. Set the value directly on the entity instance, not via `HasDefaultValue`.
- **Same trap applies to `HasDefaultValue(0)` on integers and `HasDefaultValue("")` on strings.** The default of the CLR type is always the sentinel.

## Service Method Parity

- **Batch/range methods must enforce the same guards as their single-item counterparts.** If `SignUpAsync` checks AdminOnly, duplicates, overlap, capacity, EE cap, and system-open — then `SignUpRangeAsync` must check all of those too. Missing a guard in a batch path is an authorization or data integrity bypass. Same principle for `BailRangeAsync` vs `BailAsync`, or any future bulk operation.
- **Batch operations on stateful entities must filter by valid status.** If a domain method throws on invalid state transitions (e.g., `Bail()` throws on already-Bailed signups), the caller must filter to only valid-status records before calling. Never load all records and hope they're in the right state.

## View / Controller Consistency

- **Data-creating buttons must have idempotency guards.** If clicking "Generate Shifts" twice would double-create, the button must be hidden or disabled after the first use. Applies to any bulk creation UI.
- **Success messages must reflect actual results**, not independently computed values. If the service creates N items, the message should use N from the result, not re-derive it from input parameters (which can diverge, e.g., negative counts).

## Type Safety in Views

- **No lossy casts in display logic.** `(int)duration.TotalHours` silently drops fractional hours. Use `PlusMinutes((int)duration.TotalMinutes)` or equivalent. Applies to any numeric conversion where precision matters for display.
- **JS array indices for model binding must be contiguous.** ASP.NET MVC model binding breaks on gaps (e.g., `[0], [2]` after removing `[1]`). When removing dynamic form rows, reindex remaining elements.

## One-Off Styling in Views

- **No hand-picked styling in `.cshtml`, and no page-local class to hide it.** Reject `style=` that sets a real property (`style="--custom-prop: …"` is fine), `display-*` on a non-heading, `fa-2x`+/`fa-lg`, `fs-*`, `text-white`, `bg-white`/`bg-dark`/`bg-light`, `*-subtle`, `text-bg-*`. Also reject a new `site.css` class used by one view. The fix is a shared component or a standard utility — see `memory/code/no-one-off-styling-in-views.md`.

## Content Security Policy

- **No inline event handlers.** Never use `onclick`, `onsubmit`, `onchange` etc. in HTML attributes — CSP blocks them. Use `data-*` attributes and attach event listeners in a nonce'd `<script>` block. Pattern: `data-confirm="message"` + `.addEventListener('click', ...)` in the page's script section.

## Dead Code

- **No unused variables, unreachable code, or orphan imports** in committed code. If a reviewer spots `var x = ...; // never read`, it's a reject.

## Tests Asserting an Absence

- **Reject any new per-section test asserting a section does NOT have something** — no repository, no `DbContext`, no ctor parameter of some type, no nav property, no public type beyond a named list, no assembly reference. Whatever the category: the list of things a section lacks is unbounded, there is no behaviour to regress, and the test can only fail on the deliberate edit that would update it in the same commit. Two things are NOT this: containment of something the section really *has* (a vendor SDK confined to one layer), and the repo-wide enforcers in `tests/Humans.Web.Tests/Architecture/Rules/` (exempt — though an analyzer is preferred wherever one can express the rule). `memory/architecture/no-tests-for-absences.md`.

## Test Attribute Policy

- **Bare `[Fact]` and `[Theory]` are forbidden in test code.** All test methods must use `[HumansFact]` / `[HumansTheory]` from `Humans.Testing` (30s default timeout for both). Enforced via `BannedApiAnalyzers` rule `RS0030`.
- **No `RS0030` suppressions in test code.** Pragma escape hatches (`#pragma warning disable RS0030`) are forbidden anywhere in `tests/` outside `tests/Humans.Testing/` (where the replacement attributes are declared). CI (`Forbid RS0030 suppressions in test code` step) fails the build if any are found.
- **`Timeout = 0` (or negative) on `HumansFact` / `HumansTheory` is forbidden.** The setter throws `ArgumentException` at attribute construction. To allow a longer cap on a slow test, set `Timeout = N` with `N > 30000`. Infinite timeout is not an option.
