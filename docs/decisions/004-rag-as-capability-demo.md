# 004 - RAG is a capability demo, not a metric chase

## Context
RAG improves how knowledge is delivered; it adds no per-transaction data, so it cannot lift
the CASH_OUT ceiling (decision 003).

## Decision
Build RAG (Step 5) as a stated project capability. Expectation: it HOLDS exp2's TRANSFER
performance, with the knowledge moved from a hardcoded prompt into a retrievable, auditable store.

## Consequences
exp3-rag matches exp2 (see the exp3 row in `docs/STEP6_evals_baseline.md`, ## Result).

## Revisit when
New per-transaction signals exist, or past-case precedent RAG is reconsidered.
