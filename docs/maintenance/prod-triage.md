# Prod triage

Daily unattended pass over production's warnings and errors. The [maintenance dispatcher](dispatcher.md) starts it; anyone can run it by hand: "follow docs/maintenance/prod-triage.md". Read CLAUDE.md and AGENTS.md first and follow them. Never merge, never force-push, never stall on a prompt ([`unattended-runs-never-prompt`](../../memory/process/unattended-runs-never-prompt.md)).

## Rules

- **Read production through the Humans MCP server**, not an API key. The run acts as the person the server is signed in as, so it only reads here; the triage skill's API writes (feedback replies, in-app issue changes) are not part of this job.
- **nobodies-collective/Humans is public.** Issues name no member: no names, emails, burner names or other personal data, including inside quoted log lines and stack traces. Replace them with `<redacted>`, or paraphrase the symptom. Refer to a reporter only by `fb:`/`iss:` short ID.
- **New issues go to nobodies-collective/Humans.** Dedupe against open issues here and in the fork-era backlog (`--repo peterdrier/Humans`), per the skill's Issue home.

## Steps

1. **Preflight.** Call the Humans MCP `hello`. If the server is unreachable, or `environment` is not `Production`, file one issue titled `Prod triage: Humans MCP not connected to production` with the `question` label, saying exactly what `hello` returned and what Peter should reconnect ([`questions-for-peter`](../../memory/process/questions-for-peter.md)). Skip filing if an open issue with that title exists. Then stop.
2. **Logs phase.** Read `.claude/skills/triage/SKILL.md` and run its Phase 1 against production, with these changes:
   - **Fetch (Step 1.2)** with the MCP `logs` tool: `{"errorsOnly": true, "limit": 50, "stack": true}`, then `{"limit": 50, "stack": true}` for warnings. It returns groups since the last restart, already counted. For a group whose trace you need whole, call `logs` with `at` set to its `last` time.
   - **Cron failures**: the MCP `cron` tool lists failures of the last 7 days; a failed job's message is in `logs` (search its job id). Treat each failing job like an error group.
   - **Where the skill presents options and waits (Step 1.5)**, take "Create issues for all": file an issue for each actionable, untracked group exactly as Step 1.6 specifies. Note groups already tracked, with their qualified refs.
   - **Needs Peter.** A group whose fix is a credential, a console setting or another look only Peter can do (an expired or under-scoped provider key, say) gets the `question` label and a full card, per [`questions-for-peter`](../../memory/process/questions-for-peter.md). When an open issue already covers it, comment the card there instead of filing a second one.
3. **Report** in the thread, at most 10 lines: the skill's Phase 1 summary (Step 1.7), each issue created or commented on, with a link. Never file an issue whose only content is the report. If nothing was actionable, say "Production logs clean since `<since>`" in one line.
4. **Update your row** in `docs/architecture/maintenance-log.md` only when a run also opens a PR; this job normally opens none, so normally skip it.
