---
name: base-ui-registries-are-section-populated
description: When Base needs a section's enum, push rows from `Section.Register`; Base never references section contracts. Test registry behavior, not copied row tables.
---

Base holds presentation registries keyed by section enums (the badge map, status-badge extensions) but
cannot name a section's types. **Invert the direction: the registry exposes `Register(...)` and each
section pushes its own rows from `Section.Register`.** Only a value that is Base's own vocabulary stays
a literal row.

**Why not promote the enum** into the section's Contracts (or Base) and reference it: correct for one
section, and ten sections later Base references every section's vocabulary, the coupling the split
exists to remove. Base is the home for an enum two sections genuinely branch on, not for one whose only
cross-boundary use is a colour lookup.

**How to apply:**
- **`Register` is idempotent per row.** The service collection is composed many times per process
  (a host per integration-test class, architecture tests) while a static registry outlives them all.
  The same key and value again is a no-op; the same key with a different value throws.
- A static registry is acceptable only where the read path has no DI (`TableColumn<TRow>.Badge` renders
  from a static method). Prefer an injected singleton wherever DI is reachable.
- **Do not copy registration tables into tests.** A second enum-to-CSS dictionary only repeats the
  source. Test badge rendering and registry behavior where those rules live.
- Views render enum statuses with `<status-badge value="@x.Status" />`. A helper keyed on non-enum input
  (a percentage, a string) stays where it is.
- A helper with no callers outside one section is not a registry problem: move it into the section.

**Related:** [`section-project-cycle-fix`](section-project-cycle-fix.md) ·
[`sections-are-logical-units`](sections-are-logical-units.md)
