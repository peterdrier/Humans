---
name: Discord release notes format
description: Member-facing, plain-language, grouped by area with emoji headers, 2,000 characters at most. Use whenever asked for Discord release notes.
---

Format for the Discord post that announces a production release. Present it as one copy-paste-ready markdown block; Peter posts it.

- **Header:** `**🚀 Humans update — YYYY-MM-DD**`.
- **Audience is regular members.** Lead with what they can see and use (orders, shifts, events, tickets, profile, help). Admin-only changes go lower and briefer.
- **Translate, don't transcribe.** Rewrite commit subjects as benefits in plain language ("You can now pay camp orders with SEPA…"). No SHAs, no issue or PR references, no section names from the codebase.
- **Skip entirely:** docs and maintenance commits, refactors with no behavior change, test changes. A closing "🔧 Under the hood" bullet or two may sum up the invisible work.
- **Group with emoji headers** by user-facing area (🛒 Store & payments, 📅 Shifts & events, 🎟️ Tickets & door, 🧭 Admin & navigation, 🔧 Under the hood). Pick the groups that fit; never force an empty one.
- **Hard limit: 2,000 characters**, Discord's per-message cap. Over it, cut admin and under-the-hood detail first, never the member-facing items.
- **Never include the event name** ([`no-event-name-nowhere`](../product/no-event-name-nowhere.md)).

**Why:** the community reads Discord and wants to know what changed without reading a changelog. This is the format `/release` has produced since 2026-06-12; it replaced the audience-grouped, no-emoji format Peter approved on 2026-04-15.

**How to apply:** use for any request for Discord release notes or "what should I post to Discord". Start from the release's commit list.
