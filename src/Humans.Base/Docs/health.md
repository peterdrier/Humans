<!-- freshness:triggers
  src/Humans.Base/**
  tests/Humans.Base.Tests/**
-->
<!-- freshness:flag-on-change
  Flag changes to shared contracts, caller identity, cache publication, Markdown or context registration.
-->

# Base health

## Purpose

Give each part of Humans the same way to identify people, describe access, contribute to shared pages and keep common operations predictable.

## Questions

| Question | Where the answer belongs |
|---|---|
| Who is acting, and whose record should I show? | Caller context and the Users read contract |
| What can a section contribute or ask permission to do? | Section interfaces and permission declarations |
| How do I show a person, a table or authored text? | Shared Razor components, formatting and sanitized Markdown |
| How do I refresh a read after a write? | The shared cache primitive with section-owned loaders |
| How does a section join startup and diagnostics? | Context registration, migration ordering, meters and logging |
| Who records an action or supplies personal data? | Audit and GDPR contracts with section-owned implementations |

## Structure

Keep contracts below their consumers. Share mechanisms where callers must agree on semantics. Leave data, policy decisions and workflows with the section that owns them. The Shell assembles contributions. Base owns no tables or standalone screens. See [Base](Base.md) for the boundaries.

## Invariants

- A system scope hides the HTTP identity and restores the outer scope on disposal. A missing person cannot satisfy a required identity. See `CurrentUserContext.cs#Enter` and `CurrentUserContext.cs#RequireUserId`.
- A verified primary address wins. Each getter breaks ties in its own list order and falls back to Identity if no verified row supplies an address. See `User.cs#Email` and `UserInfo.cs#Email`.
- An interrupted warmup discards partial rows. A failed replacement evicts its key. A confirmed deletion can keep a complete cache warm. See `TrackedCache.cs#EnsureWarmedAsync`, `TrackedCache.cs#ReplaceAsync` and `TrackedCache.cs#DeleteKey`.
- Sanitize after composing authored HTML. Inputs survive only as disabled checkboxes. See `SanitizedMarkdownRenderer.cs#Render`.
- Later queries leave published statistics unchanged. Declaring a gauge again keeps the original instrument and metadata. See `QueryStatistics.cs#GetSnapshot` and `MetersService.cs#Declare`.
- Runtime and design time derive the history table from the context name. Recording a baseline without running it requires empty history and an existing sentinel table. See `SectionMigrationsHistory.cs#TableFor` and `SectionMigrationRunner.cs#MigrateAsync`.

## Reserved seams

None identified.

## Deliberately omitted

No runtime dependency on other Humans assemblies. No registry of named sections, shared business repository or second source of permission decisions.

## Load-bearing choices

- Razor discovers public components and tag helpers by assembly. C# references alone cannot establish that a component is unused.
- Users owns its tables even though its core types sit here to break dependency cycles.
- An ordinary cache miss may finish after cancellation. Replacing committed data and publishing a complete snapshot require stricter checks.

## History

| Run | Date | Headline | PR |
|---|---|---|---|
| [Base](../../../docs/health/runs/2026-12-12-Base.md) | 2026-12-12 | Stabilize diagnostics and simplify cache publication | [peterdrier/Humans#3166](https://github.com/peterdrier/Humans/pull/3166) |
