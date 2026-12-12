# Review

Runs as a subagent: `doctor-reviewer` (opus high) by default (including all critical sections)
or `doctor-reviewer-light` (opus medium) for small low-stakes sections — `doctor.py review-pack`
names which, from the section. Escalate a light-section strike to `doctor-reviewer` when it
touches auth, money, or cross-section contracts.

The gate on a non-mechanical strike. The pack is the evidence: `diff.patch` is the uncommitted
change as it stood when you were dispatched (nothing moves in the tree while you judge);
`blast.md` is every name the diff removes, grepped repo-wide against the edited tree, so each hit
is a reference the sweep left; `heads.md` is the first lines of every touched file after the
edit. Read those before anything else — they replace reading the section. Grep the tree
yourself only where the pack leaves a doubt.

- **Score-blind**: no reforge scores, line counts or metrics enter the verdict. Approve only if
  you can name the concept that improved in one sentence.
- Reject regardless of what it deletes: a helper or extension pulled out only to move code, a
  bespoke query method added to a public contract (that is LINQ over the section's `Info`),
  `public` narrowed to `internal` with no caller removed, a parameter bag that only hides a
  signature, a generic action/mode dispatcher, debt moved into another section, a test removed
  or weakened, a write to a cached section's tables or cache that goes around the service its
  `Caching*` decorator wraps.
- The proposer's summary is a hypothesis. A name under *Still referenced* in `blast.md` is a
  defect unless the diff plainly intends the reference to stay; a collapse is checked against
  `docs/architecture/code-review-rules.md` and the load-bearing weirdness list in the section's
  `Docs/health.md`.
- Check what the change makes false nearby: the header comments in `heads.md`, doc claims that
  named what it removed, tests that would still pass if the change were reverted.
- Reply with the verdict; the one-sentence concept (on approve) or the specific defect (on
  reject); and the list of checks you made with one result each. Never edit anything.
