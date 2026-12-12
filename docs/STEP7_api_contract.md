# Step 7 - API contract + Policy Gate (enables parallel UI build)

## Goal
Expose the existing agent as a Web API and build a Blazor dashboard on top, so a human
can browse transactions, run the agent in two modes (system-prompt vs RAG), see its
reasoning, and compare the verdict against ground truth. The API contract below is the
FROZEN boundary between two parallel agents (backend + frontend); both build against it.

## Non-negotiable: no-leakage stays, now as an explicit Policy Gate
- The label (`is_fraud`) is served ONLY by a separate `truth` endpoint, consumed by the
  UI for the human - it NEVER enters an investigation and the agent has no tool for it.
- Enforced structurally (labels are not an agent tool) AND by a Policy Gate: a Semantic
  Kernel function-invocation filter with a tool allow-list that blocks + logs any call
  outside it. The block/allow log line is the audit trail (Observability).

## API contract (the frozen boundary)

### 1. Transactions, paginated (features only + scorer badge)
`GET /api/transactions?page=1&pageSize=50&flaggedOnly=false`
```jsonc
{
  "page": 1, "pageSize": 50, "total": 6362620,
  "items": [{
    "id": 100237, "step": 212, "type": "TRANSFER", "amount": 18100.00,
    "nameOrig": "C1234567", "oldBalanceOrig": 18100.00, "newBalanceOrig": 0.00,
    "nameDest": "C9988776", "oldBalanceDest": 0.00, "newBalanceDest": 0.00,
    "flagged": true    // cheap scorer's opinion - NOT the label
  }]
}
```
- `flaggedOnly=true` filters to scorer-flagged rows (fraud is ~0.1%, so this is the
  useful default view for a demo).
- Reads `transactions` only. No `is_fraud` field exists in this response.

### 2. Investigate one transaction - two modes
`POST /api/transactions/{id}/investigate?mode=prompt`  (exp2: grounded system prompt)
`POST /api/transactions/{id}/investigate?mode=rag`     (exp3: knowledge via playbook)
```jsonc
{
  "transactionId": 100237, "mode": "rag",
  "verdict": "Escalate",                       // flat: Clear | Escalate | NeedsMoreInfo
  "verdictDetail": "Full account drain with off-book destination",
  "reasoning": "Origin fully drained in a single TRANSFER; destination balances stay zero...",
  "evidence": ["amount == oldBalanceOrig", "newBalanceOrig == 0", "dest balances == 0"],
  "playbookCitation": "According to the fraud playbook, this is an account-takeover signature",
                                               // null when mode=prompt; may be null in rag
  "playbookRetrieved": true                    // true iff SearchPlaybook was invoked; false for prompt
}
```
- Reuses the existing exp2 / exp3 investigation paths. Verdict union stays in the domain;
  the API emits a flat DTO.
- Ratified 2026-11-27 (analyst): `verdictDetail` = Escalate reason | NeedsMoreInfo missing |
  `null` for Clear. `playbookCitation` is derived post-hoc (the sentence in which the agent
  references the playbook; the agent's structured output is unchanged). `playbookRetrieved`
  (added) comes from the SK invocation log - observability, not an agent change.
- Synchronous for the demo (button -> spinner -> result). In production this is an async
  consumer off a broker (noted in README, not built here).

### 3. Truth - separate endpoint, UI-only
`GET /api/transactions/{id}/truth`
```jsonc
{ "transactionId": 100237, "isFraud": true }   // served to the human, NEVER to the agent
```
- Lives in its own controller/path. The agent code never calls it; it is not an SK tool.

## Dashboard (Blazor, no JS)
- Paged table of transactions (features + `flagged` badge).
- Per row: buttons [Investigate - prompt] [Investigate - RAG] [Truth].
- Show the agent's reasoning + evidence; allow placing prompt-verdict | rag-verdict |
  truth side by side = a per-row "agent vs reality" view.
- Blazor only; the dashboard talks to the API contract above.

## Parallel build (git worktree, one branch each, both from the contract commit)
- `feature/api`      -> worktree `../fraud-api`  : Minimal API over the existing
  scoring + investigator (both modes), the truth endpoint (separate path), and the
  Policy Gate filter. Implements the contract.
- `feature/dashboard`-> worktree `../fraud-ui`   : Blazor dashboard. Starts against a
  MOCK of the contract (so it does not wait on the backend), then points at the real API.
- Merge both back to `main` when green.

## Policy Gate (Semantic Kernel function-invocation filter)
- Allow-list: `GetTransaction`, `GetAccountHistory`, `SearchPlaybook`.
- Any other tool call -> block + log (`POLICY BLOCK: {tool}`); allowed calls log
  `POLICY ALLOW: {tool}`. This is defense-in-depth over the structural separation.

## Verify (bring back)
- `GET /api/transactions?flaggedOnly=true` returns features-only rows with `flagged`.
- `POST .../investigate?mode=prompt` and `?mode=rag` return verdicts; RAG includes a
  citation, prompt does not.
- `GET .../truth` works and is in a separate path; confirm no investigation path reads it.
- Confirm the Policy Gate blocks a deliberately-registered dummy tool.

## Constraints
- .NET 11 / C# 15, comments in English. No-leakage holds (agent reads `transactions` only).
- Model behind `IChatCompletionService`. Update Step 7 status in CLAUDE.md.

## Result

API + Blazor dashboard, Policy Gate (merged to `main`).

- Policy Gate: allow-list `GetTransaction`/`GetAccountHistory`/`SearchPlaybook`, block+log via ILogger.
- `FraudAgent.Api`: Minimal API, modes `prompt` (exp2) / `rag` (exp3), separate `truth` endpoint
  (only code reading labels). `tests/FraudAgent.Api.Tests`: 34 green, LLM mocked (canned HTTP handler,
  no real OpenAI needed), no-leakage verified via real SQL capture (Npgsql ActivitySource).
- `FraudAgent.Dashboard`: Blazor against the frozen contract, Mock + Http clients, compare view
  (prompt | rag | truth). `FraudAgent.Dashboard.Tests`: 18 green (bUnit).
- Both built in parallel in separate git worktrees against a frozen contract, merged with zero
  conflicts. Whole solution: 52 tests green. Live E2E verified (dashboard -> real API, both modes,
  truth, UI click-through).
