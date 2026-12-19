---
name: Scope testing to what the change can actually break
description: "Scope tests by consumer. Pure prose needs no build. Test single sections locally. Script edits run the browser module tests. Cross-section or uncertain changes need `Humans.Web.Tests` and the full gate."
---

# Scope testing to what the change can actually break

Pick the test scope by what the diff can affect — the full suite is 4+ minutes and running it every step slows everything down. Use discretion (Peter, 2026-08-26):

- **Pure editorial prose** needs a link and claim check. Skip the build only when no runtime, test or tool consumes it.
- **Consumed content** follows its owner. Check the Development guide and image for `docs/design/screen-rules.md`. Test assembly help, Agent content, guides and feature sources with the owning readers. Verify the configured remote ref and cache separately for guides.
- **Tooling and instructions** need isolated fixtures for selectors, eligibility, authorization and failure paths. A green app build cannot verify a shell script or an agent prompt.
- **Single-section edits**: that section's test project is the gate — `dotnet test tests/Humans.<Section>.Tests -v quiet` builds the dependency closure and runs in seconds. That's usually enough for the PR too; CI runs the full suite anyway. A section with no test project falls back to `dotnet build Humans.slnx -v quiet`.
- **Section scripts** (`wwwroot/js`): `dotnet test` never runs the browser module tests. Run `node --test 'tests/Humans.*.Tests/Browser/*.test.*'` (under a second); CI fails the PR on them.
- **Cross-section surface** (contracts, interfaces, Base/Shell, multiple sections): add `tests/Humans.Web.Tests` (the architecture tests), and run the full `dotnet test Humans.slnx -v quiet` gate before the PR.
- **When unsure what the blast radius is**, run the full gate — discretion means judging the radius, not skipping the judgment.
