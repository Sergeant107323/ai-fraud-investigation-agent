# Step 9 - CI: self-contained integration tests (Testcontainers) + GitHub Actions

## Goal

Every push / PR runs the whole test suite automatically on GitHub Actions - with NO local
database, NO PaySim CSV and NO OpenAI key. The API tests become self-contained:
`WebApplicationFactory` (already in `ApiFixture`) + **Testcontainers** for Postgres/pgvector,
seeded with a small, committed data set.

Rule after this step: a PR is merged on **LGTM from the analyst AND a green CI run**.

## Key decisions (from the brain)

1. **Testcontainers + WebApplicationFactory** (the mature .NET pattern). The fixture starts its
   own `pgvector/pgvector:pg16` container (same image as `docker-compose.yml`), applies
   `schema.sql` + `schema_rag.sql`, then the seed.
2. **Fallback for existing environments:** if `ConnectionStrings__FraudDb` is set, the tests use
   that database instead of starting a container. This keeps the dev container working (Docker
   socket is deliberately NOT mounted there - that decision belongs to Step 12, the sandbox) and
   still allows running against the full 6.3M-row DB on Windows. CI never sets it -> Testcontainers.
3. **Seed = a small deterministic EXPORT from the real local DB**, committed as SQL
   (e.g. `tests/FraudAgent.Api.Tests/Seed/seed.sql`), produced by a small, re-runnable export
   script/tool that is also committed. Real PaySim rows, not hand-written fakes.
4. **No OpenAI anywhere in CI.** The LLM is already faked at the HTTP transport
   (`CannedOpenAIHandler`), embeddings by `FakeEmbedder`. CI must not require or reference an
   OpenAI secret.
5. **Evals stay out of CI** (real model = cost + non-determinism). CI = deterministic tests only.

## What the seed must contain (derive the exact set from the tests, then verify)

- Transaction `id=3` and the full account history the tests use (`C553264065`, `C1305486145`, ...).
- At least 50 rows matching `ScoringService.FlagPredicateSql` (list test: `pageSize=50`,
  `flaggedOnly=true`) and enough rows for the paging tests (pages 2-3 with `pageSize=7`, both
  `flaggedOnly=true/false`), plus unflagged rows so that flagged total < table total.
- `transaction_labels` rows ONLY for the seeded transaction ids (incl. `id=3` -> fraud).
  No-leakage rule unchanged: labels stay in their own table.
- `playbook_chunks`: the existing playbook chunks (real 1536-dim vectors exported from the local
  DB are fine; no OpenAI call needed). Retrieval results must carry the `.md]` source marker the
  RAG tests check.
- Keep the seed small (target well under 1 MB) and deterministic (stable ordering, fixed ids).

## Constraints

- NO-LEAKAGE rules from CLAUDE.md unchanged; the no-leakage tests must run in CI.
- Tests keep running non-parallel (`AssemblyInfo.cs`: shared SQL capture + canned LLM queue).
- Windows workflow and dev container keep working (fallback, decision 2).
- Never touch the local `fraud_pgdata` volume; never `docker compose down -v`.
- No secrets in the repo or in the workflow.

## Deliverables

1. `ApiFixture`: Testcontainers Postgres (pgvector image) + schema + seed, started once per test
   run (`IAsyncLifetime` / xUnit v3 assembly or collection fixture); fallback to
   `ConnectionStrings__FraudDb` when it is set.
2. Seed SQL + the export script/tool that regenerates it from the local DB (documented command).
3. `.github/workflows/ci.yml`: on push to `main` and on pull requests; `ubuntu-latest`;
   `actions/setup-dotnet` with .NET `11.0.x`; `dotnet build` + `dotnet test FraudAgent.slnx`;
   NuGet cache; upload test results (trx) as an artifact on failure.
4. README: CI badge + short "Tests" section (how tests run: Testcontainers by default,
   env-var fallback; no OpenAI key needed).
5. CLAUDE.md: Step 9 status + update the Commands section.

## Cleanup (no leftovers, locally or in CI)

- Test containers: the fixture disposes its Postgres container (`IAsyncLifetime.DisposeAsync`);
  keep the Testcontainers resource reaper (Ryuk) enabled so containers are removed even if a run
  crashes. Use NO named volumes for the test DB - it must be throw-away by design.
- The local `fraud_pgdata` volume and `fraud-agent-db` container are never touched by the tests.
- Workflow: `concurrency` group per branch with `cancel-in-progress: true` (a new push cancels the
  stale run); test-result artifacts uploaded only on failure with `retention-days: 7`.
- GitHub runners are ephemeral - no extra cleanup steps needed in the workflow.
- Report after a local run: `docker ps -a` shows no leftover Testcontainers containers.

## Verification (report each)

1. Locally on Windows with `ConnectionStrings__FraudDb` UNSET: `dotnet test` starts a
   Testcontainers Postgres and all tests are green (52 or more).
2. Locally with `ConnectionStrings__FraudDb` set to the full DB: still green.
3. Inside the dev container (env var set via `.env`): still green.
4. GitHub Actions run on the PR: green, and the log shows no OpenAI secret used.
5. Negative check: temporarily break the no-leakage boundary on a throwaway commit (e.g. a tool
   query that touches `transaction_labels`) -> CI goes red on the no-leakage test. Revert.
6. Seed size and test-run duration in CI recorded in CLAUDE.md.

## Out of scope

- Evals in CI, the tool-execution sandbox (Step 12), Docker socket in the dev container,
  non-root dev container user, branch-protection settings on GitHub (manual, Sergei).

## Result

Done in PR #5 (squash). Run links are on the PR.

- **Seed:** `tests/FraudAgent.Api.Tests/Seed/seed.sql` = 153,021 bytes (149 KiB), 1,754 lines. 843
  real PaySim `transactions` (ids <= 800 plus the full history of the two accounts the tests use;
  64 flagged by the scorer, 779 not), 843 `transaction_labels` for the SAME ids (7 fraud), 3
  `playbook_chunks` with their real vectors. Deterministic: two exports gave identical md5.
  Regenerate: `bash scripts/export-test-seed.sh` (read-only on `fraud-agent-db`).
- **CI time:** whole job 43-48 s (setup-dotnet ~9 s, build ~10 s, test ~17 s, NuGet cache hit).
  Local: 52 tests in ~10 s on Testcontainers (Windows).
- **Design notes:** the fixture passes the connection string via `UseSetting` and a guard fails the
  run if the API host does not use the intended database. The workflow has an extra
  `Annotate failed tests` step (failed test names become annotations); no secrets involved.
  `gh` is not installed locally; CI was read through the GitHub API and the plugin.

### Verification report

1. **Windows, env var unset:** 52/52 green (Api 34 + Dashboard 18). `docker events`: Ryuk and the
   `pgvector/pgvector:pg16` container created, started, destroyed; Ryuk gone after ~6 s.
   `docker ps -a` shows no leftovers, no new volumes.
2. **Env var = full DB:** 52/52 green in 7 s, NO container started; DB still 6,362,620 rows.
3. **Dev container** (temporary `.env`, no Docker socket inside): 52/52 green, no Testcontainers
   started; `.env` and the dev container removed afterwards (no `down -v`).
4. **GitHub Actions on the PR:** green (run 48914704727, 48 s; later green run 48915145363, 43 s).
   The workflow has no `secrets.`; the log mentions neither OpenAI nor API keys (only the
   runner's own `Secret source: Actions` line).
5. **Negative check:** leak commit `b12df3e816073796eca6684d407eea0e0fb14efe` (GetTransaction
   selects `transaction_labels.is_fraud`) -> CI **red**, run 48915015230, failed tests
   `NoLeakageTests.Investigate_QueriesFeaturesOnly_NeverLabels` (prompt and rag) shown as
   annotations. Revert `f6fe5446567f1e9af807de78b34b4a8f40defd7a` -> green again, run
   48915145363. Both commits vanish on squash; the tool file is identical to `main`.
6. **Recorded:** seed size and CI time above, one-line status in `CLAUDE.md`.
