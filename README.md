# AI Fraud Investigation Agent

An LLM-driven agent on **.NET 11 / C# 15** that **investigates** flagged financial
transactions and writes a human-readable case report with a verdict. It does **not**
classify fraud with machine learning: a rule-based scoring layer flags suspicious
transactions, and the agent reasons about *why* a flagged transaction looks suspicious —
like a human fraud analyst — then recommends **clear** or **escalate**.

A portfolio project demonstrating **".NET + AI agents"**: tool calling, RAG, reliability,
and evals — built on backend strengths, not Python/ML.

## Non-negotiable design rule: no data leakage

The ground-truth label (`is_fraud`) lives in a **separate table** (`transaction_labels`)
that the agent and its tools **never read**. The agent sees **features only** (the
`transactions` table). Labels are used **only** in the eval step to score the agent. This
is enforced structurally: the only code that touches labels is the eval harness.

## Architecture

```
scoring layer (rule-based, no labels)  ──flags a tx──▶  Semantic Kernel agent
                                                          │
                                   tools (features only): GetTransaction,
                                   GetAccountHistory, SearchPlaybook (RAG)
                                                          │
                                           structured case report
                                      Verdict = Clear | Escalate | NeedsMoreInfo
                                                          │
                                     eval harness ──compares vs labels──▶ metrics
```

- **Agent loop:** Semantic Kernel orchestrates investigate → call tools → reason → report.
- **Model:** OpenAI via the first-party SK connector, held behind `IChatCompletionService`
  so the vendor/model swaps with one line (dev model `gpt-4.1-mini`, configurable).
- **Verdict:** a C# 15 discriminated `union` kept in pure domain logic; the LLM emits a
  flat DTO via OpenAI structured output, which is mapped into the union.
- **RAG:** a fraud-pattern playbook embedded into pgvector; the agent retrieves guidance
  with the `SearchPlaybook` tool (knowledge only — no transaction rows are embedded).

## Stack

- .NET 11 / C# 15 (`union` types in domain logic)
- PostgreSQL + pgvector (Docker)
- Semantic Kernel 1.82 + `Microsoft.SemanticKernel.Connectors.OpenAI`
- OpenAI: `gpt-4.1-mini` (chat), `text-embedding-3-small` (embeddings, behind `IEmbedder`)
- Npgsql (plain SQL in the tools)
- Dataset: PaySim (full ~6.36M rows)

## Project layout

```
docker-compose.yml          Postgres + pgvector
schema.sql                  transactions + transaction_labels (+ indexes)
schema_rag.sql              playbook_chunks (pgvector, hnsw)
docs/STEP*.md               step specs
docs/playbook/*.md          RAG knowledge (fraud typologies)
src/FraudAgent.Ingest       PaySim loader (Npgsql binary COPY)
src/FraudAgent.Agent        agent, tools, scoring, domain, eval, RAG
evals/eval_set.json         the frozen, balanced eval set (reproducible)
```

## Running it

Prerequisites: Docker, .NET 11 SDK, the PaySim CSV from Kaggle (`ealaxi/paysim1`).

```bash
# 1. Database
docker compose up -d
docker exec -i fraud-agent-db psql -U fraud -d fraud < schema.sql
docker exec -i fraud-agent-db psql -U fraud -d fraud < schema_rag.sql

# 2. Secrets (stored by dotnet user-secrets, never committed)
cd src/FraudAgent.Agent
dotnet user-secrets set "OpenAI:ApiKey" "<your-openai-key>"
dotnet user-secrets set "ConnectionStrings:FraudDb" "Host=localhost;Port=5432;Username=fraud;Password=fraud;Database=fraud"

# 3. Load PaySim (put the CSV in data/)
dotnet run -c Release --project src/FraudAgent.Ingest -- data/<paysim>.csv --mode all

# 4. Investigate one flagged case
dotnet run --project src/FraudAgent.Agent

# 5. RAG: embed the playbook, then run the RAG eval
dotnet run --project src/FraudAgent.Agent -- rag-ingest
dotnet run --project src/FraudAgent.Agent -- exp3-rag 25

# 6. Evals (same frozen set each run)
dotnet run --project src/FraudAgent.Agent -- eval 25   # baseline
dotnet run --project src/FraudAgent.Agent -- exp2 25   # grounded prompt
```

## Results (50-case balanced eval: 25 fraud + 25 legit, frozen set)

Prediction mapping: `Escalate` ⇒ fraud; `Clear`/`NeedsMoreInfo` ⇒ not fraud.

| Run | Prompt | Precision | Recall | Accuracy | F1 |
|-----|--------|-----------|--------|----------|-----|
| baseline | unmodified | 40% | 16% | 46% | 0.229 |
| exp1 | aggressive hint | 50% | 100% | 50% | 0.667 |
| exp2 | EDA-grounded hint | **100%** | 52% | 76% | **0.684** |
| exp3-rag | playbook via retrieval | **100%** | 52% | 76% | **0.684** |

**The story these numbers tell:**

- **baseline under-flags** — it waits for a downstream cash-out that this dataset does not
  record, so it clears most fraud (recall 16%).
- **exp1 over-flags** — "always escalate" hits 100% recall but escalates *everything*
  (precision only 50% because the set is balanced; on the real ~0.67% base rate it would be
  ~0.7%). A degenerate win, not a real one.
- **exp2 is the honest win** — a hint grounded in our own EDA (for a `TRANSFER`, the fraud
  tell is the destination balances staying at zero = money moved off-book) gives **100%
  precision, zero false alarms**, catching every fraudulent transfer.
- **exp3-rag matches exp2** — the same knowledge, now retrieved from the pgvector playbook
  instead of hardcoded in the prompt: same quality, but maintainable and auditable.

**The data ceiling (a deliberate finding).** Every residual miss is a `CASH_OUT`. Fraudulent
and legitimate cash-outs are near-indistinguishable on the available features (amounts
overlap, destination balances reconcile for both). Neither feature engineering nor RAG can
lift this — the separating signal (device, velocity, account-graph, KYC age) is simply not
in PaySim. This is a dataset limit, not a model failure.

## Notes

- Secrets live in `dotnet user-secrets` (outside the repo). `appsettings.json` holds only
  the non-secret model id.
- The raw PaySim CSV is large and is git-ignored; download it from Kaggle into `data/`.
