# Agent Section Phase 0 Prototype

Throwaway prototype for issue [#526](https://github.com/nobodies-collective/Humans/issues/526). Validated feasibility of the in-app AI helper agent, now shipped — current architecture lives in [the Agent section](../../src/Sections/Humans.Agent/Docs/Agent.md).

## What it does

1. Builds a preload corpus from the repo: the curated `PRELOAD_SECTIONS` list under `docs/sections/*.md` and each section's `ISectionAccessMatrix` contribution in `Section.cs` — feature specs and section help are dropped (dynamic fetches in the production hybrid design).
2. Runs each of the 20 curated questions in [`questions.yaml`](questions.yaml) against **Claude Sonnet 4.6** and **Claude Haiku 4.5**, with Anthropic prompt caching enabled for the corpus.
3. Writes per-question markdown transcripts and a cost/latency summary to `transcripts/`.

Results informed the go / no-go recommendation (historical — the agent section shipped; current architecture in [the Agent section](../../src/Sections/Humans.Agent/Docs/Agent.md)).

## Running it (cmd.exe)

```cmd
cd /d H:\source\Humans\.worktrees\agent-design-526\tools\agent-spike
set ANTHROPIC_API_KEY=sk-ant-...
pip install -r requirements.txt
python run.py
```

Expected total API spend: **~$4** (20 questions × 2 models, full-corpus preload with caching).

## Outputs

| File | Purpose |
|------|---------|
| `transcripts/<model>_<question_id>.md` | One markdown file per (model, question) pair — for side-by-side review |
| `transcripts/summary.jsonl` | Machine-readable record of every turn (tokens, cost, latency, answer) |
| `transcripts/cost_report.md` | Per-model totals and averages |

## Notes

- Transcript artifacts (both `transcripts/` and `transcripts-full-corpus/`) are committed so PR reviewers can read the answers inline.
- `transcripts-full-corpus/` holds the initial two-question run with the entire 126K-token corpus preloaded — establishes the quality ceiling but hit Anthropic Tier-1 ITPM rate limits (30K/min for Sonnet, 50K for Haiku), forcing a smaller preload.
- `transcripts/` holds the full 20-question run with a ~24K-token rate-limit-friendly preload (7 high-signal section invariants + access matrix), throttled to stay under ITPM.
- The production design uses hybrid preload + dynamic fetch; the spike demonstrates quality on both the ceiling and the tier-1-feasible configuration.
- Haiku 4.5 uses the dated model id `claude-haiku-4-5-20251001` per Anthropic's current naming.
- Corpus is assembled at run time from the worktree — re-run after spec/feature doc edits to see the effect.
