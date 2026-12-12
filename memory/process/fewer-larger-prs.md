---
name: Prefer fewer, larger PRs
description: "Planning how to split agreed work into PRs: default to one PR for work that belongs together. Each PR costs a build, a preview environment and Peter's attention."
---

Work that belongs together ships as one PR. Don't slice it into a PR per item.

**Why:** Peter, 2026-12-02, on a plan to split one issue into five PRs: "5 PRs is 5 build cycles, 5 different testing environments, and often I'm not going to look at them." He said "not always": it is a default, not an absolute.

**How to apply:** Split only when a part has to deploy or be judged on its own: a database drop that waits on his approval, a change that must reach production before the next one starts, or unrelated work that would make the PR impossible to revert. Never ask Peter how to slice; decide.
