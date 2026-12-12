# AI Fraud Investigation Agent

## What this is

An LLM-driven agent (on .NET) that **investigates** flagged financial transactions and writes a case report with a verdict (clear / escalate).
No ML classifier: a scoring layer flags, the agent reasons about _why_. Portfolio project for ".NET + AI agents" (tool calling, RAG, reliability, evals).

## Non-negotiable design rules

1. **NO DATA LEAKAGE.** The ground-truth label (`is_fraud`) lives in a SEPARATE table
   (`transaction_labels`). The agent and its tools must NEVER read it. It is used ONLY
   in the eval step to score the agent. This is a hard rule - do not relax it.
2. The agent sees **features only** (the `transactions` table).
3. **Structured data -> SQL tools. Unstructured knowledge -> RAG.** Never embed
   transaction rows into the vector store.
4. **Start simple; add the next level only when the current one breaks.**

## Architecture (the "harness")

- **Agent loop:** Semantic Kernel: investigate -> call tools -> reason -> report.
- **Tools:** `GetTransaction`, `GetAccountHistory`, `SearchPlaybook` (C# over Postgres).
- **RAG:** fraud-pattern playbook in pgvector (`playbook_chunks`); never transaction rows.
- **Eval:** verdicts vs `transaction_labels` (precision / recall), fixed frozen set.
- **Policy Gate:** SK filter (`src/FraudAgent.Agent/Policy/NoLeakagePolicyFilter.cs`): allow-list, block (`PolicyViolationException`) + log.
- **API + Dashboard:** `FraudAgent.Api` / `FraudAgent.Dashboard` (`docs/STEP7_api_contract.md`); only `truth` reads labels.

## Stack

- .NET 11 / C# 15 (SDK 11.0.100). Union types (`union Verdict(Clear, Escalate)`) work with
  default LangVersion, no polyfill needed.
- PostgreSQL + pgvector (Docker, `docker-compose.yml`), compose project `aifraudinvestigationagent`,
  container `fraud-agent-db`, volume `aifraudinvestigationagent_fraud_pgdata`. **Never
  `docker compose down -v`** (and never a second volume/container with these names) - it holds
  the 6.3M-row load (~350s to rebuild).
- Semantic Kernel 1.82.0. **Model:** OpenAI via `Microsoft.SemanticKernel.Connectors.OpenAI`, behind `IChatCompletionService`, dev `gpt-4.1-mini` (why not Anthropic: `docs/decisions/001-model-openai-via-sk.md`).
- Embeddings: OpenAI `text-embedding-3-small` (1536-dim) behind `IEmbedder` (`docs/decisions/002-embeddings-behind-iembedder.md`).
- Data access: Npgsql (plain SQL in the tools).
- Dataset: PaySim, FULL 6,362,620 rows loaded (is_fraud=true: 8,213, ~0.129% base rate).

## Conventions

- Code comments in English.
- Keep union types in **pure domain logic** only, not at serialization/EF/SK boundaries.
- Each step is small and verified before moving on.
- Commit messages: keep the `Co-Authored-By: Claude` trailer; do NOT add `Claude-Session` links
  or any other session URLs (the repo is public).

- Token hygiene: run `dotnet build`/`dotnet test` with `-v q` and report only the summary + errors;
  never cat large files (`data/*`, seed SQL with vectors, CI logs) - use `wc` / `head` / `grep`;
  get tests green locally before pushing; on a CI failure read only the failed step
  (`gh run view --log-failed`).

## Commands

```
# DB
docker compose up -d
docker exec -i fraud-agent-db psql -U fraud -d fraud < schema.sql
docker exec -i fraud-agent-db psql -U fraud -d fraud < schema_rag.sql

# Ingest (full PaySim; put the CSV in data/)
dotnet run -c Release --project src/FraudAgent.Ingest -- data/<file>.csv --mode all

# RAG
dotnet run --project src/FraudAgent.Agent -- rag-ingest

# Evals (same frozen eval_set.json every run)
dotnet run --project src/FraudAgent.Agent -- eval 25          # baseline
dotnet run --project src/FraudAgent.Agent -- exp1 25
dotnet run --project src/FraudAgent.Agent -- exp2 25
dotnet run --project src/FraudAgent.Agent -- exp3-rag 25

# API + Dashboard (ports: Windows 5080/5056; dev container 15080/15056 on the host)
dotnet run --project src/FraudAgent.Api
dotnet run --project src/FraudAgent.Dashboard

# Tests (52 total: 34 Api + 18 Dashboard). Api tests start a throw-away pgvector
# Testcontainers DB (needs Docker); ConnectionStrings__FraudDb set = use that DB instead.
dotnet test FraudAgent.slnx

# Regenerate the committed test seed (read-only export from fraud-agent-db)
bash scripts/export-test-seed.sh
```

## Status

| Step | What | Status | Spec / result |
|---|---|---|---|
| 1 | Postgres + schema | done | `docs/STEP01-05_foundation.md` |
| 2 | PaySim ingest (full dataset) | done | `docs/STEP01-05_foundation.md` |
| 3 | `GetTransaction` + SK agent loop | done | `docs/STEP01-05_foundation.md` |
| 4 | Scoring + investigation, union Verdict | done | `docs/STEP4_scoring_investigation.md`, `docs/STEP01-05_foundation.md` |
| 5 | RAG playbook (pgvector) | done | `docs/STEP01-05_foundation.md` |
| 6 | Evals, frozen set | done (exp2: P 100% / F1 0.684) | `docs/STEP6_evals_baseline.md` |
| 7 | API + Blazor dashboard + Policy Gate | done (52 tests) | `docs/STEP7_api_contract.md` |
| 8 | Dev container | done | `docs/STEP8_devcontainer.md` |
| 9 | CI: Testcontainers + GitHub Actions | done (52 tests, ~45 s in CI) | `docs/STEP9_ci.md` |
| 10 | Coding agent (hands) in the dev container | planned | `docs/STEP10_agent_devcontainer.md` |
| 11 | Split CLAUDE.md (core vs on-demand) | done | `docs/STEP11_claude_md_split.md` |
| 12 | Sandboxed tool execution (threat model; Docker-socket decision) | planned, no spec yet | - |

## How we work

- **Step specs live in `docs/STEPx_*.md`** - read the relevant one before implementing a step.
- Architecture & decisions come from the "brain" (the chat). They are written here first.
- The "hands" (Claude Code) implement against this file and update the status above.
- Keep this file the single source of truth so brain and hands never drift.
- Each step goes through a PR. The analyst reviews in the PR; a review comment "LGTM" on the
  latest commit = approval to merge (single GitHub account, so no formal approve). LGTM is tied
  to the commit it was left on - check the PR for new commits after it; if there are any, the
  LGTM is stale and needs a fresh review.
- After Step 9: a PR merges only with `[arch]:` LGTM on the latest commit AND a green CI run on that commit.
- Exception: spec/docs-only changes written by the analyst (`docs/STEPx_*.md`, CLAUDE.md status,
  README wording) may go straight to `main`. Any code, config, workflow or test change goes
  through a PR - no exceptions.
- Comment prefixes in PRs: hands - `[core]:`, analyst - `[arch]:`. LGTM counts only from `[arch]:` (one GitHub account for both).
- Read `docs/STEPx_*.md` only for the step you are working on, and `docs/decisions/*.md` only
  when the task touches that decision. When a step is done, write its result into its STEP file
  and update its one row in the status table here - do not append history to this file.

## Where detail lives

- step specs + results: `docs/STEPx_*.md`
- decisions and their reasons: `docs/decisions/*.md`
- eval outputs: `evals/*.json`
