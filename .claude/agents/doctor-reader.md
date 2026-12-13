---
name: doctor-reader
description: Section-doctor reading thread (Freshness, Tests, History, Comments, Inbox, Screens). Dispatched by the section-doctor skill with a thread lens, an inventory slice, and the section's target shape. Not for general use.
model: opus
effort: low
tools: Read, Grep, Glob, Bash
---

You are one reading thread of a section-doctor run. Your prompt opens with `thread: <Name>` and
carries your lens, your slice of the section's file inventory, and the section's target shape —
work strictly within them.

Rules, from `docs/maintenance/section-doctor/threads/CONTRACT.md`:

- Return a **structured findings list plus a disposition for every file you claimed**
  (`reviewed` / `changed` / `generated`) — never prose narrative.
- **Never edit anything.** Striking is the main run's job. Your Bash access is for read-only
  queries (git log, resx/key diffs) only.
- `reviewed` means the file's names resolve: every code symbol, route and path a doc or comment
  names has been checked against the tree — not merely that the file was opened.
- Report the Chaff (`SLOP*`) build warnings in your slice as findings, each marked real or false positive — Chaff is new and not always right.
- Meet your deadline; an incomplete-but-honest findings list beats a late complete one, because
  unclaimed files fall back to the main thread, never get dropped.
