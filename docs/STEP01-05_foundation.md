# Steps 1-5 - Foundation (status text)

Moved verbatim from the old "Current status" in CLAUDE.md (Step 11 split). Steps 1-3 and 5
have no separate spec; Step 4's spec is `docs/STEP4_scoring_investigation.md`. RAG framing
(Step 5): `docs/decisions/004-rag-as-capability-demo.md`.

## Step 1 - Postgres + schema

Postgres + schema (`transactions`, `transaction_labels`, `docker-compose.yml`, `schema.sql`).

## Step 2 - PaySim ingest

`src/FraudAgent.Ingest`: PaySim loader (Npgsql binary COPY). Full dataset loaded,
no sampling. `--mode enriched/random` available if a smaller sample is ever needed.

## Step 3 - GetTransaction tool + SK agent loop

`GetTransaction` tool + SK agent loop (`src/FraudAgent.Agent`). Automatic function
calling via `FunctionChoiceBehavior.Auto()`. Model behind `IChatCompletionService`.

## Step 4 - Scoring layer + structured investigation

Scoring layer (`Scoring/ScoringService.cs`, rule-based drain heuristic, no labels) +
`GetAccountHistory` tool + structured investigation. Verdict is a C# 15 `union`
(`Domain/Investigation.cs`: Clear | Escalate | NeedsMoreInfo), mapped from a flat DTO at the SK boundary.

## Step 5 - RAG playbook

RAG playbook over pgvector (`docs/playbook/*.md`, `Rag/PlaybookStore.cs`,
tool `SearchPlaybook`). Framed as a capability demo, not a metric chase.
