# AI Fraud Investigation Agent

## What this is

An LLM-driven agent (on .NET) that **investigates** flagged financial transactions
and produces a human-readable case report with a verdict. It does **not** classify
fraud with machine learning: a scoring layer flags suspicious transactions, and this
agent reasons about _why_ a flagged transaction looks suspicious - like a human fraud
analyst would - then writes up the case and recommends clear / escalate.

Goal: a portfolio project demonstrating ".NET + AI agents" (tool calling, RAG,
reliability, evals), built on backend strengths - not Python/ML.

## Non-negotiable design rules

1. **NO DATA LEAKAGE.** The ground-truth label (`is_fraud`) lives in a SEPARATE table
   (`transaction_labels`). The agent and its tools must NEVER read it. It is used ONLY
   in the eval step to score the agent. This is a hard rule - do not relax it.
2. The agent sees **features only** (the `transactions` table).
3. **Structured data -> SQL tools. Unstructured knowledge -> RAG.** Never embed
   transaction rows into the vector store.
4. **Start simple; add the next level only when the current one breaks.**

## Architecture (the "harness")

- **Agent loop:** Semantic Kernel orchestrates investigate -> call tools -> reason -> report.
- **Tools:** plain C# functions over Postgres (`GetTransaction`, `GetAccountHistory`, `SearchPlaybook`).
- **RAG:** fraud-pattern playbook embedded in pgvector (`playbook_chunks`); knowledge only, never transaction rows.
- **Eval:** compare the agent's verdict against `transaction_labels` (precision / recall), via a fixed frozen set.
- **Policy Gate:** SK `IFunctionInvocationFilter` (`Policy/NoLeakagePolicyFilter.cs`) enforces a tool
  allow-list; any other call is blocked (`PolicyViolationException`) and logged. Defense-in-depth
  over the structural no-leakage separation (labels are not a tool).
- **API + Dashboard:** Minimal API (`FraudAgent.Api`) + Blazor (`FraudAgent.Dashboard`) against a
  frozen contract (`docs/STEP7_api_contract.md`); `truth` endpoint is the ONLY API code reading labels.

## Stack

- .NET 11 / C# 15 (SDK 11.0.100). Union types (`union Verdict(Clear, Escalate)`) work with
  default LangVersion, no polyfill needed.
- PostgreSQL + pgvector (Docker, `docker-compose.yml`), compose project `aifraudinvestigationagent`,
  container `fraud-agent-db`, volume `aifraudinvestigationagent_fraud_pgdata`. **Never
  `docker compose down -v`** (and never a second volume/container with these names) - it holds
  the 6.3M-row load (~350s to rebuild).
- Semantic Kernel 1.82.0. **Model:** OpenAI via `Microsoft.SemanticKernel.Connectors.OpenAI`,
  behind `IChatCompletionService` (one-line vendor/model swap). Dev model `gpt-4.1-mini`.
  (Anthropic.SDK 5.10.0 is binary-incompatible with SK 1.82.0 - MEAI version mismatch; revisit later.)
- Embeddings: OpenAI `text-embedding-3-small` (1536-dim) behind `IEmbedder` (Voyage AI swaps in later).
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

# Tests (52 total: 34 Api + 18 Dashboard)
dotnet test FraudAgent.slnx
```

## Current status

- [x] **Step 1** - Postgres + schema (`transactions`, `transaction_labels`, `docker-compose.yml`, `schema.sql`).
- [x] **Step 2** - `src/FraudAgent.Ingest`: PaySim loader (Npgsql binary COPY). Full dataset loaded,
  no sampling. `--mode enriched/random` available if a smaller sample is ever needed.
- [x] **Step 3** - `GetTransaction` tool + SK agent loop (`src/FraudAgent.Agent`). Automatic function
  calling via `FunctionChoiceBehavior.Auto()`. Model behind `IChatCompletionService`.
- [x] **Step 4** - Scoring layer (`Scoring/ScoringService.cs`, rule-based drain heuristic, no labels) +
  `GetAccountHistory` tool + structured investigation. Verdict is a C# 15 `union`
  (`Domain/Investigation.cs`: Clear | Escalate | NeedsMoreInfo), mapped from a flat DTO at the SK boundary.
- [x] **Step 5** - RAG playbook over pgvector (`docs/playbook/*.md`, `Rag/PlaybookStore.cs`,
  tool `SearchPlaybook`). Framed as a capability demo, not a metric chase.
- [x] **Step 6** - Evals (`Eval/EvalHarness.cs`), fixed balanced set (`evals/eval_set.json`, seed
  `fraud-eval-v1`, 25 fraud + 25 legit). Labels used ONLY in eval code, never by the agent.
  **Results** (same frozen set each run):
  | Run | Precision | Recall | Accuracy | F1 | Note |
  |---|---|---|---|---|---|
  | baseline | 40% | 16% | 46% | 0.229 | under-flags (waits for a cash-out signal that never appears) |
  | exp1 (drain hint) | 50% | 100% | 50% | 0.667 | over-steer: escalates everything, no discrimination |
  | exp2 (EDA-grounded hint) | **100%** | 52% | 76% | 0.684 | catches all TRANSFER fraud, 0 false alarms |
  | exp3 (RAG) | **100%** | 52% | 76% | 0.684 | identical to exp2 - same knowledge, now retrievable/auditable |

  **EDA finding:** TRANSFER fraud leaves destination balances at 0 (money off-book) in 99.4% of cases -
  a clean, single-row signal. **CASH_OUT is a confirmed DATASET CEILING** (not a model failure): amounts
  overlap, destination balances reconcile for fraud too, no mule-feed/twin-transfer pattern (0%). Neither
  feature engineering nor RAG-precedent can lift it - the separating signal (device, velocity,
  account-graph) isn't in PaySim's features. Root cause: PaySim's `isFraud` is assigned by the simulator's
  agent-behavior rules, not derived from features, and fraudulent cash-outs are generated to resemble
  legitimate ones (see README for the full writeup + two empirically-rejected candidate signals).
  We do not chase CASH_OUT further. All results/misses: `evals/eval_results_*.json`.
- [x] **Step 7** - API + Blazor dashboard, Policy Gate (merged to `main`).
  - Policy Gate: allow-list `GetTransaction`/`GetAccountHistory`/`SearchPlaybook`, block+log via ILogger.
  - `FraudAgent.Api`: Minimal API, modes `prompt` (exp2) / `rag` (exp3), separate `truth` endpoint
    (only code reading labels). `tests/FraudAgent.Api.Tests`: 34 green, LLM mocked (canned HTTP handler,
    no real OpenAI needed), no-leakage verified via real SQL capture (Npgsql ActivitySource).
  - `FraudAgent.Dashboard`: Blazor against the frozen contract, Mock + Http clients, compare view
    (prompt | rag | truth). `FraudAgent.Dashboard.Tests`: 18 green (bUnit).
  - Both built in parallel in separate git worktrees against a frozen contract, merged with zero
    conflicts. Whole solution: 52 tests green. Live E2E verified (dashboard -> real API, both modes,
    truth, UI click-through).
- [x] **Step 8** - Dev container (spec: `docs/STEP8_devcontainer.md`). Branch
  `feature/devcontainer` (worktree `../fraud-devcontainer`), PR #1.
  - Linux dev container alongside the existing Postgres (reuses `fraud_pgdata`/`fraud-agent-db`,
    compose project name pinned so a worktree can't fork the volume). `.env.example` only, no real
    secrets in git. `remoteUser: root` is a **deliberate temporary choice** - switching to a
    non-root user is planned as a follow-up (not done, not blocking).
  - `Directory.Build.props` redirects container build output to `artifacts.linux/` (keyed on
    `DOTNET_RUNNING_IN_CONTAINER`) so Windows and Linux builds never clobber each other's `bin`/`obj`.
  - Container apps published on host ports 15080/15056 (distinct from Windows-local 5080/5056),
    bound to `127.0.0.1` only (these apps spend the OpenAI key - not safe to expose on the LAN).
  - Verified: 52 tests green in-container; Windows build/test (no restore) unaffected after a
    container build; all four ports live at once; container dashboard reachable from the Windows
    browser (investigate id=3 -> Escalate, truth -> FRAUD).

- [ ] **Step 9** - CI: Testcontainers + GitHub Actions (spec: `docs/STEP9_ci.md`).
  Self-contained API tests (WebApplicationFactory + Testcontainers pgvector + committed seed
  exported from the real DB; env-var fallback to an existing DB), no OpenAI key in CI.
  After this step a PR merges on analyst LGTM **and** green CI.
- [ ] **Step 10** - Sandboxed tool execution for the agent (threat model, isolated runtime;
  owns the Docker-socket decision). Spec to be written.

## How we work

- **Step specs live in `docs/STEPx_*.md`** - read the relevant one before implementing a step.
- Architecture & decisions come from the "brain" (the chat). They are written here first.
- The "hands" (Claude Code) implement against this file and update the status above.
- Keep this file the single source of truth so brain and hands never drift.
- Detailed step-by-step verification logs live in git commit messages and `evals/*.json`, not here -
  this file tracks decisions, current state, and key numbers.
- Each step goes through a PR. The analyst reviews in the PR; a review comment "LGTM" on the
  latest commit = approval to merge (single GitHub account, so no formal approve). LGTM is tied
  to the commit it was left on - check the PR for new commits after it; if there are any, the
  LGTM is stale and needs a fresh review.
- Exception: spec/docs-only changes written by the analyst (`docs/STEPx_*.md`, CLAUDE.md status,
  README wording) may go straight to `main`. Any code, config, workflow or test change goes
  through a PR - no exceptions.
