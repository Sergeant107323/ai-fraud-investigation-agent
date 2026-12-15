# AI Fraud Investigation Agent

[![CI](https://github.com/Sergeant107323/ai-fraud-investigation-agent/actions/workflows/ci.yml/badge.svg)](https://github.com/Sergeant107323/ai-fraud-investigation-agent/actions/workflows/ci.yml)

An LLM-driven agent on **.NET 11 / C# 15** that **investigates** flagged financial
transactions and writes a human-readable case report with a verdict. It does **not**
classify fraud with machine learning: a rule-based scoring layer flags suspicious
transactions, and the agent reasons about *why* a flagged transaction looks suspicious -
like a human fraud analyst - then recommends **clear** or **escalate**.

A portfolio project demonstrating **".NET + AI agents"**: tool calling, RAG, a Policy
Gate, evals, and a Blazor dashboard - built on backend strengths, not Python/ML.

**Built agent-first and spec-driven:** spec → coding agent → pull request → analyst review + CI gate.
See [How it was built](#how-it-was-built).

![The Blazor dashboard - per-row prompt vs RAG verdicts, compared against ground truth](docs/dashboard.png)

## What's in it

- **Agent** - Semantic Kernel orchestrates investigate → call tools → reason → structured verdict.
- **Two knowledge strategies, A/B comparable** - a grounded **system prompt** vs a **RAG**
  playbook retrieved from pgvector. Both are measured on the same frozen eval set.
- **Policy Gate** - a Semantic Kernel function-invocation filter enforces a tool allow-list
  and audits every call, so the no-leakage rule is a runtime guarantee, not a comment.
- **Evals** - a fixed, balanced set scored against ground-truth labels (precision / recall).
- **Dashboard** - a Blazor UI to browse transactions, run the agent in both modes, read its
  reasoning, and compare the verdict against ground truth, side by side.

## How it was built

Agent-first and spec-driven, with a clear split of roles:

- **"Brain" (human + analyst chat)** owns architecture and decisions. Each step is written
  first as a spec under `docs/STEPx_*.md` with its intent (*why*), non-goals and
  verification checks; `CLAUDE.md` is the single source of truth both sides work from.
- **"Hands" (Claude Code)** implements a step against its spec on a feature branch and opens
  a **pull request**. A merge needs the analyst's LGTM on the latest commit **and** a green CI
  run. Everything goes through a PR - code, config, tests and docs, specs included; `main` is
  protected (no direct pushes, no bypass).
- **CI as a guardrail:** GitHub Actions runs every test on every PR with no secrets; a
  deliberately leaking commit (a tool reading `transaction_labels`) was pushed once to prove the
  no-leakage test turns CI red, then reverted.
- **Verification over trust:** a change is accepted on evidence (tests, the frozen eval set,
  the no-leakage checks), not on how plausible the generated code looks.

The API + dashboard were built **in parallel by two agents** working in separate git
worktrees against a **frozen API contract** (`docs/STEP7_api_contract.md`) - they never saw
each other's code and merged with zero conflicts and zero integration fixes.

## Results (50-case balanced eval: 25 fraud + 25 legit, frozen set)

Prediction mapping: `Escalate` ⇒ fraud; `Clear`/`NeedsMoreInfo` ⇒ not fraud.

| Run | Prompt | Precision | Recall | Accuracy | F1 |
|-----|--------|-----------|--------|----------|-----|
| baseline | unmodified | 40% | 16% | 46% | 0.229 |
| exp1 | aggressive hint | 50% | 100% | 50% | 0.667 |
| exp2 | EDA-grounded hint | **100%** | 52% | 76% | **0.684** |
| exp3-rag | playbook via retrieval | **100%** | 52% | 76% | **0.684** |

**The story these numbers tell:**

- **baseline under-flags** - it waits for a downstream cash-out this dataset does not
  record, so it clears most fraud (recall 16%).
- **exp1 over-flags** - "always escalate" hits 100% recall but escalates *everything*
  (precision only 50% because the set is balanced; on the real ~0.67% base rate it would be
  ~0.7%). A degenerate win, not a real one.
- **exp2 is the honest win** - a hint grounded in our own EDA (for a `TRANSFER`, the fraud
  tell is the destination balances staying at zero = money moved off-book) gives **100%
  precision, zero false alarms**, catching every fraudulent transfer.
- **exp3-rag matches exp2** - the same knowledge, now retrieved from the pgvector playbook
  instead of hardcoded: same quality, but maintainable and auditable.

**The CASH_OUT limit (a deliberate finding).** Every residual miss is a `CASH_OUT`:
fraudulent and legitimate cash-outs are near-indistinguishable on *single-transaction*
features (amounts overlap, destination balances reconcile for both). Neither feature
engineering nor RAG lifts this with the fields used here - the separating signal is
multi-transaction (velocity, account-graph, behavioral). See **Roadmap**.

**Empirically tested - two hypotheses, both rejected.**
(1) *Single-transaction balance pattern* (origin and destination both drained to zero):
15 true frauds vs 5,018 false positives (precision 0.3%). ~99% of fraudulent cash-outs have
the destination balance increasing, exactly like legitimate ones.
(2) *Account-history / sequence* (the origin received a large inbound transfer shortly
before - the mule chain): zero fraudulent cash-outs matched (precision 0%, recall 0%). In
this data the fraudulent TRANSFER and CASH_OUT originate from the same victim account, not a
traceable mule chain.
CASH_OUT is undetectable here on both single-transaction and sequence features: the
separating signal (device, account age, external graph) is not in the dataset. The ceiling
is a confirmed data limit.

**Why - it's baked into the data generation.** Per the PaySim dataset description
(Kaggle `ealaxi/paysim1`; Lopez-Rojas et al., *PaySim: A Financial Mobile Money Simulator
for Fraud Detection*, EMSS 2016), `isFraud` marks transactions made by the simulation's
fraudulent agents - modeling account takeover, "empty the funds by transferring to another
account and then cashing out of the system" - not a feature-based rule. Fraudulent cash-outs
are generated to resemble legitimate ones, so no observable feature separates them by
construction. The dataset's only built-in detection rule, `isFlaggedFraud`, is a naive
threshold (a single transfer over 200,000) and does not address CASH_OUT.

## Non-negotiable design rule: no data leakage

The ground-truth label (`is_fraud`) lives in a **separate table** (`transaction_labels`)
that the agent and its tools **never read**. The agent sees **features only** (the
`transactions` table). Labels are used **only** to score the agent (and to reveal "truth"
to the *human* in the dashboard, through a separate endpoint the agent cannot call).

This is enforced two ways - **defense in depth**:
1. **Structurally** - labels are not an agent tool; the agent has no way to reach them.
2. **Policy Gate** - a Semantic Kernel function-invocation filter with a tool allow-list
   (`GetTransaction`, `GetAccountHistory`, `SearchPlaybook`). Any call outside it is
   **blocked and logged** - the log line is the audit trail.

## Isolation & environments

No-leakage is one layer of a deliberate, **layered** isolation model: each layer isolates a
different thing, so a gap in one is contained by the next (*defense in depth*). What matters
is less "it works" than **what is isolated from what**:

| Layer | Isolates | From | Status |
|-------|----------|------|--------|
| **Data** - `transaction_labels` in a separate table | the ground-truth label | the agent & its tools (features only) | shipped |
| **Policy Gate** - SK function-invocation filter, tool allow-list | which tools may run | anything off the allow-list, at runtime (block + log) | shipped |
| **Dev container** - Linux container on a pinned compose project | the build / test / run environment | the host; reproducible, data-volume-safe | shipped (Step 8) |
| **Coding agent in a container** - Claude Code runs inside the dev container, non-root, own repo clone, scoped token | the AI coding agent itself | host secrets, system folders, the owner DB credentials; read-only DB role, egress allow-list | planned (Step 10) |
| **Sandboxed tool execution** - isolated runtime for the agent's tools | the agent's side effects | host filesystem, DB credentials, network (blast-radius control) | planned (Step 12) |

These are intentional, not incidental: the compose project name is **pinned** so a worktree
folder can't fork the 6.3M-row data volume; the Docker socket is **deliberately not** mounted
into the dev container (that attack surface belongs to the Step 12 sandbox, not here); and the
dev container is a **second** environment - the original local workflow keeps working
unchanged. Step 12 will carry an explicit **threat model** for the tool-execution sandbox:
what the agent is isolated *from* (host, credentials, network) and the blast radius if a tool
misbehaves.

## Architecture

```
                         GET /api/transactions (paged, features + scorer flag)
  Blazor dashboard ────  POST /api/transactions/{id}/investigate?mode=prompt|rag
   (browse, compare)     GET  /api/transactions/{id}/truth  ← separate path, human-only
          │                                   │
          ▼                                   ▼
   scoring layer (rule-based, no labels) ──flags──▶ Semantic Kernel agent
                                                       │   ▲
                              POLICY GATE (allow-list, │   │ tools (features only):
                              block + log) ────────────┘   │ GetTransaction,
                                                           │ GetAccountHistory,
                                                           │ SearchPlaybook (RAG)
                                           structured case report
                                      Verdict = Clear | Escalate | NeedsMoreInfo
                                                           │
                                     eval harness ──compares vs labels──▶ metrics
```

- **Model:** OpenAI via the first-party SK connector, behind `IChatCompletionService`, so
  the vendor/model swaps with one line (dev model `gpt-4.1-mini`).
- **Verdict:** a C# 15 discriminated `union` kept in pure domain logic; the LLM emits a
  flat DTO via structured output, mapped into the union.
- **RAG:** a fraud-pattern playbook embedded into pgvector; the agent retrieves guidance
  with the `SearchPlaybook` tool (knowledge only - no transaction rows are embedded).

## Stack

- .NET 11 / C# 15 (`union` types in domain logic)
- PostgreSQL + pgvector (Docker)
- Semantic Kernel + `Microsoft.SemanticKernel.Connectors.OpenAI`
- OpenAI: `gpt-4.1-mini` (chat), `text-embedding-3-small` (embeddings, behind `IEmbedder`)
- ASP.NET Core Minimal API + **Blazor** dashboard (no JavaScript)
- Npgsql (plain SQL in the tools)
- Dataset: PaySim (full ~6.36M rows)

## Project layout

```
docker-compose.yml          Postgres + pgvector
schema.sql                  transactions + transaction_labels (+ indexes)
schema_rag.sql              playbook_chunks (pgvector, hnsw)
docs/STEP*.md               step specs (incl. STEP7 API contract)
docs/playbook/*.md          RAG knowledge (fraud typologies)
src/FraudAgent.Ingest       PaySim loader (Npgsql binary COPY)
src/FraudAgent.Agent        agent, tools, scoring, domain, eval, RAG, Policy Gate
src/FraudAgent.Api          Minimal API over the agent (the STEP7 contract)
src/FraudAgent.Dashboard    Blazor eval-explorer UI
*.Tests                     unit + integration tests (52 green)
evals/eval_set.json         the frozen, balanced eval set (reproducible)
```

## The dashboard

An interactive eval-explorer, not a production triage tool. For a flagged transaction it
shows three columns side by side:

- **Agent · prompt** - the verdict from the grounded-prompt strategy, with reasoning + evidence.
- **Agent · RAG** - the verdict from the RAG strategy, with a "playbook retrieved" badge and
  the citation it used.
- **Reality** - the ground-truth label, shown to the *human only*, with each verdict scored
  **caught fraud / missed fraud / false alarm** by the same rule the eval uses.

The scorer flags ~19% of the dataset (a deliberately wide net - high recall, low precision);
the point of the dashboard is to watch the agent do the *precision* work the scorer cannot.

## Running it

Prerequisites: Docker, .NET 11 SDK, the PaySim CSV from Kaggle (`ealaxi/paysim1`).

```bash
# 1. Database
docker compose up -d
docker exec -i fraud-agent-db psql -U fraud -d fraud < schema.sql
docker exec -i fraud-agent-db psql -U fraud -d fraud < schema_rag.sql

# 2. Secrets (dotnet user-secrets, never committed)
cd src/FraudAgent.Agent
dotnet user-secrets set "OpenAI:ApiKey" "<your-openai-key>"
dotnet user-secrets set "ConnectionStrings:FraudDb" "Host=localhost;Port=5432;Username=fraud;Password=fraud;Database=fraud"

# 3. Load PaySim (put the CSV in data/)
dotnet run -c Release --project src/FraudAgent.Ingest -- data/<paysim>.csv --mode all

# 4. Embed the RAG playbook
dotnet run --project src/FraudAgent.Agent -- rag-ingest

# 5. Evals (same frozen set each run)
dotnet run --project src/FraudAgent.Agent -- eval 25     # baseline
dotnet run --project src/FraudAgent.Agent -- exp2 25     # grounded prompt
dotnet run --project src/FraudAgent.Agent -- exp3-rag 25 # RAG

# 6. API + dashboard (two shells)
dotnet run --project src/FraudAgent.Api          # http://localhost:5080
dotnet run --project src/FraudAgent.Dashboard    # opens the UI, talks to :5080

# tests (the API tests start their own throw-away Postgres via Testcontainers - Docker required)
dotnet test
```

## Tests

52 tests, green, and **no OpenAI key needed**: the LLM is mocked behind `IChatCompletionService`
and the embedder is faked, so the tests are deterministic. The crown-jewel test is the
**no-leakage / Policy Gate** check: a non-allow-listed tool call is blocked and logged, and only
the `truth` endpoint reads labels. The rest cover the API contract (shape, `flaggedOnly` filtered
total, pagination), verdict mapping, and the dashboard components (bUnit).

The API tests hit real SQL on a throw-away `pgvector/pgvector:pg16` database that
Testcontainers starts (schema + a small committed seed, `tests/FraudAgent.Api.Tests/Seed/seed.sql`,
~150 KiB, regenerated read-only by `scripts/export-test-seed.sh`), so a fresh clone needs only
Docker. Set `ConnectionStrings__FraudDb` to use an existing database instead (e.g. inside the dev
container, which has no Docker socket). GitHub Actions runs the same on every push to `main` and
every PR; a change that makes the agent read `transaction_labels` turns CI red.

The test seed is a PaySim excerpt under CC BY-SA 4.0; see `tests/FraudAgent.Api.Tests/Seed/`.

## Dev container

A Linux dev container (`.devcontainer/`) runs the whole solution next to the existing
Postgres - a **second** environment that leaves the Windows workflow untouched.

- **Open:** VS Code → *Reopen in Container*, or by hand:
  `docker compose -f docker-compose.yml -f docker-compose.dev.yml up -d dev` then
  `… exec dev bash`.
- **Env vars** (user-secrets from `%APPDATA%` aren't visible inside the container): copy
  `.env.example` → `.env` (gitignored) and set `ConnectionStrings__FraudDb` (points at the
  `db` service) and `OpenAI__ApiKey`.
- **Run the apps** inside the container (launchSettings uses `localhost`, so bind `0.0.0.0`):
  ```
  dotnet run --project src/FraudAgent.Api        -- --urls http://0.0.0.0:5080
  dotnet run --project src/FraudAgent.Dashboard  -- --urls http://0.0.0.0:5056
  ```
- **Ports** - the container apps are published on **distinct** host ports, so they can run at
  the **same time** as the Windows-local apps without clashing:

  | | API | Dashboard |
  |---|---|---|
  | **Windows** (local) | http://localhost:5080 | http://localhost:5056 |
  | **Container** (host side) | http://localhost:15080 | http://localhost:15056 |

  Inside the container the Dashboard still calls the API at `http://localhost:5080` (same
  container, server-to-server). The host-side ports are bound to `127.0.0.1` only (not all
  interfaces) - these apps spend the OpenAI key on every investigation, so they must not be
  reachable from the LAN.
- **Separate build outputs:** `Directory.Build.props` redirects the container's `bin`/`obj` to
  `artifacts.linux/` (only when `DOTNET_RUNNING_IN_CONTAINER=true`), so container and Windows
  builds never clobber each other - no "restore to fix it" when switching. Windows is unchanged.
- **⚠️ Volume:** the compose project name is pinned (`name: aifraudinvestigationagent`) so a
  worktree folder can't fork the data - the container reuses the existing `fraud_pgdata`
  volume (6.3M rows). **Never** `docker compose down -v`; it deletes that data (~350s to reload).

## Roadmap

- **Model / vendor comparison** - swap the chat model behind `IChatCompletionService` and
  re-run the same frozen eval set, comparing quality through the eval harness (the design
  already supports a one-line swap; a natural extension of the prompt/RAG experiments).
- **CASH_OUT detection** - needs a richer dataset (device, account age, velocity, external
  graph); on PaySim it is undetectable *by construction* (see the CASH_OUT note above), so
  this is deferred pending better data, not in progress on this one.
- **Real-time** - the synchronous investigate call becomes an async consumer off a broker;
  verdicts emitted to Kafka as an audit/event stream for reporting.
- **Reliability** - retries, backoff, idempotency around the model and tools.

## Notes

- Secrets live in `dotnet user-secrets` (outside the repo). `appsettings.json` holds only
  the non-secret model id; the dashboard's dev `FraudApi:BaseUrl` points at the local API.
- The raw PaySim CSV is large and git-ignored; download it from Kaggle into `data/`.

## License

Code: [MIT](LICENSE).
The test seed `tests/FraudAgent.Api.Tests/Seed/seed.sql` is an excerpt of the PaySim dataset
(Lopez-Rojas, Elmir, Axelsson, EMSS 2016; Kaggle `ealaxi/paysim1`) and is licensed separately
under [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/), not MIT.
The full dataset is not included; download it from Kaggle.
