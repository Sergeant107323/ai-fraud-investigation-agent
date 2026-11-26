# Step 6 - Evals (baseline measurement)

## Goal
Measure the agent's investigation quality against ground-truth labels, so we can
improve (system prompt / RAG) and PROVE the change with numbers. Establish a BASELINE
now (agent as-is), then re-run after each change. The eval set is FIXED so runs compare.

## 1. Build a fixed, balanced eval set
- The agent only investigates FLAGGED transactions, so the eval set is a sample of
  transactions FLAGGED by the scoring heuristic.
- Among the flagged, use the labels ONLY to balance the set: pick ~25 flagged cases where
  is_fraud = true and ~25 where is_fraud = false (total ~50). This lets us measure both
  recall (catch the frauds) and precision (don't over-escalate).
- Use a fixed seed / store the chosen transaction ids so EVERY run uses the SAME cases
  ("the same exam each time" - essential for before/after comparison).
- Labels are used ONLY to build and score the set. They are NEVER passed to the agent.
  (No-leakage still holds: the agent's tools read `transactions` only.)

## 2. Run the agent on each eval case
- For each transaction id in the eval set, run the full investigation (same as Step 4).
- Collect the verdict: Escalate / Clear / NeedsMoreInfo.

## 3. Score against labels
- Map: Escalate => predicted fraud. Clear / NeedsMoreInfo => predicted not fraud.
  (Report NeedsMoreInfo count separately too, so we see how often the agent punts.)
- Compute the confusion matrix: TP, FP, FN, TN.
- Compute precision, recall, accuracy (F1 if easy).
- Save the MISSES (false negatives + false positives) WITH the agent's reasoning, so we
  can diagnose failure modes (like id=3).

## 4. Output
- Print a clear summary: counts, precision, recall, accuracy, NeedsMoreInfo count.
- Save per-case results (id, verdict, label, correct?) to a file (eval_results.json or csv)
  so runs can be compared.
- Tag the run (e.g. "baseline") to label before/after.

## 5. Cost / size
- Keep the eval set ~50 cases (configurable). ~50 investigations x a few tool calls is
  cheap on gpt-4.1-mini, but don't balloon N. One run over the set, no extra loops.

## 6. First experiment - AFTER baseline only
- Once baseline numbers exist, test the hypothesis from the id=3 miss: add a hint to the
  system prompt ("a full origin drain + zero destination balances is a strong takeover
  signal even without a visible cash-out") and RE-RUN the SAME eval set. Compare recall.
- Do NOT bake this hint in for the baseline run - the baseline must be the unchanged agent.

## Verify / bring back
- The baseline summary: confusion matrix + precision/recall/accuracy + NeedsMoreInfo count.
- Confirm the eval set is fixed (same ids on re-run) and labels never reached the agent.

## Constraints
- .NET 11 / C# 15, comments in English. No-leakage holds (agent reads `transactions` only).
- Keep model behind IChatCompletionService. Update Step 6 status in CLAUDE.md.
