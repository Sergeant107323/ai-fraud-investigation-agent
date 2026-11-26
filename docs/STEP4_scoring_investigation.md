# Step 4 - Scoring layer + investigation report

## Goal
Turn the agent into a real fraud investigator: a simple scoring layer FLAGS
suspicious transactions (by heuristic, NOT by label), and the agent INVESTIGATES
a flagged one - gathering facts via tools, reasoning about the drain/takeover
pattern, and producing a structured case report with a verdict.

## 1. Scoring layer (rule-based, NO labels)
A small service/method that flags a transaction as suspicious. NO machine learning,
NO reading `transaction_labels`. Heuristic for the PaySim drain/takeover pattern:
- type is TRANSFER or CASH_OUT, AND
- the origin account is (near) fully drained: `amount` ~= `oldbalance_org`
  and `newbalance_org` ~= 0.
Return the flagged transaction id(s). For this step, flagging ONE case to investigate
is enough. Keep the heuristic in one small, readable method.
(The scoring layer is deliberately dumb - the intelligence is the agent's investigation.)

## 2. New tool: GetAccountHistory
`GetAccountHistory(string accountId)` -> returns that account's transactions
(FEATURES only, from `transactions`, NEVER `transaction_labels`), ordered by step.
Lets the agent trace the chain, e.g. "did the destination immediately cash out what it
received?". Cap the rows returned (e.g. a relevant window of N) to keep context small.

## 3. Investigation flow
- Input: a flagged transaction id (from the scoring layer).
- The agent uses GetTransaction + GetAccountHistory to gather the facts.
- It reasons about whether this matches the account-drain / money-mule takeover pattern.
- It produces a structured case report.

## 4. Case report (structured output)
A record with:
- transactionId
- verdict: a C# 15 union `Verdict` = Clear | Escalate(reason) | NeedsMoreInfo(missing)
  (union lives in domain logic only, per CLAUDE.md conventions)
- reasoning: the human-readable "why" (what the agent saw)
- evidence: the key facts it based the verdict on (balances, the chain)
Map the LLM output into this structure - use SK structured output / a clear schema so
the verdict is reliably parseable, not free text.

## 5. Keep cost tiny
Investigate ONE flagged case. A handful of tool calls + one reasoning pass.

## 6. Verify (bring back)
- Pick a flagged transaction (from the scoring layer).
- Run the investigation.
- Show: which tools the LLM called (GetTransaction + GetAccountHistory), and the final
  case report (verdict + reasoning + evidence).
- Confirm NO tool or query touched `transaction_labels`.

## Out of scope (later)
- No RAG yet (Step 5), no evals (Step 6), no batch processing, no UI.
- Just: flag one -> investigate -> structured report with a verdict.

## Constraints
- .NET 11 / C# 15, comments in English.
- No-leakage rule holds everywhere (scoring + tools read `transactions` only).
- Keep model behind IChatCompletionService (swappable). Update Step 4 status in CLAUDE.md.
