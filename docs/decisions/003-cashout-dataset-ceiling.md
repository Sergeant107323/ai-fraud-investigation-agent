# 003 - CASH_OUT is a dataset ceiling and is not chased further

## Context
Fraudulent and legitimate CASH_OUT are not separable on PaySim's features. Evidence and root
cause (PaySim's label generation): `docs/STEP6_evals_baseline.md` (## Result) and README.

## Decision
Closed as a chase (brain + analysis agreed, 2026-11-26): no further feature engineering and no
RAG-precedent attempts for CASH_OUT on this dataset. It is a data limit, not a model failure.

## Consequences
All residual eval misses are CASH_OUT; the portfolio states this as a finding, not a bug.

## Revisit when
A dataset carries the separating signals (device/IP, velocity, account-graph, KYC age).
