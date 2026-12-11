# Step 11 - Split CLAUDE.md: always-loaded core vs on-demand detail

## Goal

Cut the context every Claude Code session pays at launch. CLAUDE.md is loaded in full
at the start of every session (and imports with `@path` are loaded with it), so step
history, result tables and verification detail in it are paid for every time, even
when the task has nothing to do with them.

Target: CLAUDE.md holds only what every session needs; detail moves to files that are
read only when the task touches them. **Nothing is lost** - every fact ends up in
exactly one place.

Basis (Claude Code docs, "How Claude remembers your project"):
- Target under 200 lines per CLAUDE.md; longer files consume more context and reduce adherence.
- `@path` imports do NOT reduce context cost - imported files load with the importing file.
- `.claude/rules/*.md` with a `paths:` frontmatter field load only when Claude works with
  matching files. Rules without `paths:` load at launch.
- Nested `CLAUDE.md` in a subdirectory loads on demand, when Claude reads/writes/edits a file there.
- A CLAUDE.md that only tells Claude in words to read another file: Claude sees it only if it
  decides to open it. => anything that must always hold stays in CLAUDE.md itself.

## Target layout

### 1. CLAUDE.md (always loaded) - target <= ~6 KB / <= 120 lines

Keep, condensed:
- What this is (2-3 sentences).
- Non-negotiable design rules 1-4 - **verbatim, unchanged**.
- Architecture (the harness) - one bullet per component, no history.
- Stack - versions, DB names, the **"Never `docker compose down -v`"** warning verbatim, model/embeddings
  one line each with the reason pointing to the decision file.
- Conventions + token hygiene - unchanged.
- Commands - unchanged (used in almost every session).
- **Status table**, one row per step: `Step | What | Status | Spec / result`.
  Example row: `6 | Evals, frozen set | done | docs/STEP6_evals_baseline.md`.
  Key numbers allowed in one cell max (e.g. "exp2: P 100% / F1 0.684").
- "How we work" - unchanged, plus one new rule (below).
- A short **"Where detail lives"** list (plain paths in backticks, NO `@` imports):
  - step specs + results: `docs/STEPx_*.md`
  - decisions and their reasons: `docs/decisions/*.md`
  - eval outputs: `evals/*.json`

Add to "How we work":
> Read `docs/STEPx_*.md` only for the step you are working on, and `docs/decisions/*.md` only
> when the task touches that decision. When a step is done, write its result into its STEP file
> and update its one row in the status table here - do not append history to this file.

### 2. docs/STEPx_*.md (on demand) - add a "## Result" section

Move from CLAUDE.md "Current status" into the matching STEP file's `## Result`:
- Step 6: the full results table (baseline / exp1 / exp2 / exp3), the EDA finding (TRANSFER
  99.4% off-book signal), the CASH_OUT dataset-ceiling conclusion and its root cause.
- Step 7: Policy Gate details, API modes, test counts per project, worktree/frozen-contract note,
  live E2E verification.
- Step 8: dev container decisions (`remoteUser: root` as deliberate temporary choice,
  `artifacts.linux/` redirect, ports 15080/15056 bound to 127.0.0.1 and why), verification.
- Steps 1-5 have no STEP file: create `docs/STEP01-05_foundation.md` holding their current
  status text (ingest modes, scoring heuristic, union Verdict mapping, RAG framing).

### 3. docs/decisions/*.md (on demand) - short ADRs

One file per decision, format: Context / Decision / Consequences / Revisit when. Max ~1 KB each.
- `001-model-openai-via-sk.md` - Anthropic.SDK 5.10.0 binary-incompatible with SK 1.82.0
  (MEAI mismatch); OpenAI connector behind `IChatCompletionService`; revisit when versions align.
- `002-embeddings-behind-iembedder.md` - text-embedding-3-small 1536-dim; Voyage swap = one
  registration + pgvector column dimension.
- `003-cashout-dataset-ceiling.md` - why CASH_OUT is not chased.
- `004-rag-as-capability-demo.md` - RAG holds exp2 performance, not a metric chase.

### 4. Optional, only if it pays off: `.claude/rules/` with `paths:`

Not required in this step. Candidate later: rules that matter only for one area
(e.g. Dashboard/bUnit conventions scoped to `src/FraudAgent.Dashboard/**`). Do not move the
non-negotiable rules there.

## Also fix (stale)

- Step 10 row says "Spec to be written" but `docs/STEP10_agent_devcontainer.md` exists -
  set the row to point at it with the correct status.

## Out of scope

- No code, config or test changes. Docs only.
- Do not reword the non-negotiable rules or the `down -v` warning.
- Do not use `@path` imports anywhere in this split.

## Acceptance

1. `wc -c CLAUDE.md` <= ~6 KB and `wc -l CLAUDE.md` <= 120 (report both numbers, before/after).
2. **Nothing lost:** produce a checklist in the PR description - every bullet/table row of the
   old "Current status" and "Stack" sections mapped to its new location (file + heading).
   Any line that was dropped must be named and justified (e.g. exact duplicate).
3. Non-negotiable rules 1-4, the `down -v` warning and the Commands block are byte-identical
   to before (show the diff hunk is empty for them).
4. Every path referenced from CLAUDE.md exists (`ls` each one).
5. No `@` imports added (`grep -n "^@\|[^`]@docs" CLAUDE.md` returns nothing).
6. Goes through a PR (docs-only, but it rewrites the single source of truth, so the analyst
   reviews it); merge on LGTM.

## Verification after merge

Start a fresh Claude Code session, run `/context all` and compare the Memory files size
with the pre-split number. Report the before/after in the PR.
