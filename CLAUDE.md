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
- **Tools:** plain C# functions over Postgres (e.g. GetTransaction, GetAccountHistory).
- **Retrieval (later):** RAG over a fraud-pattern playbook + past case reports (pgvector).
- **Eval:** compare the agent's verdict against `transaction_labels` (precision / recall).
- **Policy Gate:** a Semantic Kernel `IFunctionInvocationFilter` (`Policy/NoLeakagePolicyFilter.cs`)
  enforces a tool allow-list (`GetTransaction`, `GetAccountHistory`, `SearchPlaybook`); any other
  tool call is blocked (`PolicyViolationException`) and logged. Block/allow log lines are the
  audit trail. Defense-in-depth over the structural no-leakage separation (labels are not a tool).

## Stack

- .NET 11 / C# 15. **Verified 2026-11-26:** SDK 11.0.100 (GA) installed via winget;
  `dotnet new console` targets `net11.0`. Union types work with the DEFAULT LangVersion -
  no `<LangVersion>preview</LangVersion>` and no polyfill needed
  (`union Verdict(Clear, Escalate)` + switch compiles and runs).
  (For the record: on SDK 10 it needed preview + a hand-written `IUnion`/`UnionAttribute` polyfill.)
- PostgreSQL + pgvector, run via Docker (docker-compose.yml)
- Semantic Kernel for agent orchestration (1.82.0)
- **Model: OpenAI via first-party `Microsoft.SemanticKernel.Connectors.OpenAI`.**
  Dev model `gpt-4.1-mini` (config key `OpenAI:Model`, swappable). Chosen 2026-11-26
  after a spike: Anthropic.SDK 5.10.0 is binary-incompatible with SK 1.82.0
  (SK forces Microsoft.Extensions.AI >=10.5.0; Anthropic.SDK calls a 10.3.0 API that
  10.5 removed -> MissingMethodException). The Anthropic lib's auto function calling
  works fine WITHOUT SK, so revisit if the version matrix aligns later.
- Embeddings: **OpenAI `text-embedding-3-small` (1536-dim)** for dev, chosen 2026-11-26 to
  avoid a second API key and start RAG now (design rule 4). Kept behind an `IEmbedder`
  interface so Voyage AI (the original stack pick) swaps in by changing one registration +
  the pgvector column dimension.
- Data access: Npgsql (plain SQL in the tools)
- Dataset: PaySim, sampled to ~100k rows (readable fields: type, amount, balances, orig/dest)
- Never `docker compose down -v` - the `fraud_pgdata` volume holds the 6.3M-row load (~350s to rebuild).

## Conventions

- Code comments in English.
- Keep union types (C# 15) in **pure domain logic** (e.g. the `Verdict` type), NOT at
  serialization / EF / Semantic Kernel boundaries where support may still be immature.
- Each step is small and verified before moving on.

## Current status (update as we go)

- [x] Step 1 - Postgres + schema: `transactions`, `transaction_labels` (docker-compose.yml, schema.sql)
  - verified: container `fraud-agent-db` up (pgvector/pgvector:pg16, pgvector 0.8.7 available),
    schema applied, `\dt` shows both tables + 3 indexes. Apply with:
    `docker exec -i fraud-agent-db psql -U fraud -d fraud < schema.sql`
- [x] Step 2 - ingest PaySim into the two tables
  - `src/FraudAgent.Ingest` (Npgsql binary COPY, two passes: features -> transactions,
    labels -> transaction_labels; idempotent TRUNCATE + reload in one DB tx).
    Skips PaySim's `isFlaggedFraud` (our own scoring layer flags, Step 4).
    `CommandTimeout=0` on the bulk connection (COPY completion > default 30s on 6M rows).
  - LOADED 2026-11-26: FULL dataset, `--mode all`, no sampling. Verified counts:
    transactions = 6,362,620 / transaction_labels = 6,362,620 / is_fraud=true = 8,213
    (true base rate ~0.129%). Load took ~350s.
  - Modes still available for later: `--mode enriched` (all fraud + random legit up to
    `--rows`, fixed `--seed`) and `--mode random` (uniform sample). If 6.3M rows prove
    heavy for the agent/eval loop, switch to an enriched ~100k sample then.
  - Re-run: `dotnet run -c Release --project src/FraudAgent.Ingest -- data/<file>.csv --mode all`
- [x] Step 3 - first tool `GetTransaction` + minimal Semantic Kernel agent loop
  - `src/FraudAgent.Agent`: SK Kernel + OpenAI chat-completion from config; model held
    behind `IChatCompletionService` so vendor/model swap is one line (`builder.AddOpenAIChatCompletion`).
  - Tool `GetTransaction(long id)` = SK plugin over Npgsql; queries ONLY `transactions`
    (features), returns a small JSON record; missing id -> "not found" string, no throw.
    `transaction_labels` is never referenced (grep: only in "NOT touched" comments).
  - Automatic function calling via `FunctionChoiceBehavior.Auto()`; an
    `IAutoFunctionInvocationFilter` logs each auto-invoke.
  - VERIFIED 2026-11-26: prompt "Look up transaction 1 and describe what it shows." ->
    LLM auto-called `Transactions.GetTransaction` (filter + tool log, Calls=1) and
    described the row correctly. One prompt, no loop (minimal spend).
  - Config: `OpenAI:ApiKey` + `ConnectionStrings:FraudDb` (user-secrets),
    `OpenAI:Model` (appsettings.json). Run: `dotnet run --project src/FraudAgent.Agent`.
  - DESIGN PRINCIPLE: the model lives behind `IChatCompletionService`; agent logic never
    depends on the vendor. Planned task (Step 6): swap vendor/model and compare quality
    via evals, now that swapping is a config change.
- [x] Step 4 - scoring layer flags a transaction -> agent investigates -> writes a report
  - Scoring (`Scoring/ScoringService.cs`): rule-based, NO ML, NO labels. Flags the drain
    pattern (type TRANSFER/CASH_OUT, origin near-fully drained: amount~=oldbalance_org,
    newbalance_org~=0). WHERE clause = the heuristic; ORDER BY only picks an illustrative
    case (TRANSFER to a C-account with a traceable chain). Flags ONE id to investigate.
  - New tool `GetAccountHistory(accountId)` (`Tools/TransactionTools.cs`): account's rows
    as origin OR dest, ordered by step, capped 20. Features only. Both tools are one plugin.
  - Verdict is a C# 15 union (`Domain/Investigation.cs`): Clear | Escalate(reason) |
    NeedsMoreInfo(missing), kept PURE DOMAIN. At the SK boundary the LLM emits a flat DTO
    (enum Decision + reason/missing/evidence) via OpenAI structured output
    (`ResponseFormat = typeof(CaseReportDto)`); Program maps DTO -> union (reliable parse).
  - VERIFIED 2026-11-26: flagged id=3 (TRANSFER 181.00, origin emptied). LLM auto-called
    GetTransaction then GetAccountHistory on BOTH origin and destination (filter log), then
    returned a structured report. Verdict Clear (dest had broad legit-looking history, no
    immediate cash-out). Correctness is deferred to Step 6 evals - the agent never saw labels.
  - NO-LEAKAGE confirmed: grep over src/FraudAgent.Agent for `transaction_labels`/`is_fraud`
    finds only 2 "NOT read" comments; no SQL touches labels. One prompt, handful of tools.
- [x] Step 5 - RAG: fraud-pattern playbook via pgvector (capability demo; past-case precedent deferred)
  - DONE 2026-11-26. pgvector store `playbook_chunks` (vector(1536) + hnsw cosine, `schema_rag.sql`);
    playbook in `docs/playbook/*.md` (3 grounded entries, knowledge only - no rows/labels).
    Code in `Rag/`: `IEmbedder`/`OpenAIEmbedder` (Microsoft.Extensions.AI, non-deprecated),
    `PlaybookStore` (ingest + cosine search), `PlaybookSearchPlugin` (SK tool `SearchPlaybook`).
    Run modes: `rag-ingest`, `rag-search <q>`, `rag-demo`, `exp3-rag [n]`.
  - VERIFIED: ingest = 3 chunks x1536. Retrieval on point (transfer-zero query -> transfer entry;
    cash-out query -> cash-out entry). `rag-demo` on id=3 (the original baseline miss): the LLM
    auto-called Playbook.SearchPlaybook and its verdict CITES the playbook ("According to the
    fraud playbook, this pattern is a strong signature of account takeover") - proof RAG fired
    and grounded the reasoning, not a hardcoded hint.
  - RESULT `exp3-rag` on the SAME frozen set: TP=13 FP=0 FN=12 TN=25 | precision 100% | recall 52%
    | accuracy 76% | F1 0.684 | NMI=0 - IDENTICAL to exp2. Exactly the honest expectation: the
    TRANSFER knowledge now lives in a retrievable, auditable store instead of a hardcoded prompt
    string, same quality; all 12 FN are still CASH_OUT (data ceiling, unchanged, as predicted).
    No-leakage held: playbook holds knowledge only; the agent still reads `transactions` only.
    Results: `evals/eval_results_exp3-rag.json`.
  - DEFERRED: past-case precedent RAG. Per the Step 6 CONCLUSION it cannot lift CASH_OUT (matches
    on the same non-separating features), so it would be mechanics-demo only; skipped for now.
  - FRAMING (confirmed 2026-11-26): build RAG as a CAPABILITY DEMO (it is a stated project
    goal), NOT to chase metrics. Honest expectation: it should HOLD exp2's TRANSFER performance
    and will NOT claim CASH_OUT gains (data ceiling, see Step 6 CONCLUSION). Value = move the
    TRANSFER knowledge out of a hardcoded prompt string into a maintainable, auditable retrieval
    layer + demonstrate the RAG mechanics in .NET.
  - WHERE THIS FITS (the tuning ladder, cheapest first): (1) prompt - Step 6 experiments;
    (2) RAG - deliver that knowledge at scale + precedent; (3) new structured features/tools -
    the only real fix for the CASH_OUT blind spot; (4) model swap. RAG improves KNOWLEDGE
    delivery, it does NOT add new per-transaction data, so it cannot break the data-bound
    CASH_OUT ceiling - it mainly scales the good TRANSFER signal and trims false alarms.
  - PLAN: playbook of fraud typologies (e.g. the off-book TRANSFER drain signature we found)
    as retrievable entries; optionally past confirmed cases as precedent. New SK tool
    `SearchPlaybook(query)` or retrieval injected into the prompt. Embeddings via Voyage AI,
    stored in pgvector. Measure with the SAME eval harness/frozen set as another tagged run.
  - NO-LEAKAGE for RAG (must get right): playbook is generic knowledge (safe). Past-case RAG
    must be built from a SEPARATE train split with the eval set EXCLUDED (else leakage/overfit),
    must store narrative/patterns NOT raw transaction rows (design rule 3), and the agent still
    never reads `is_fraud`.
- [x] Step 6 - evals: score agent verdicts vs `transaction_labels` (baseline + exp1/exp2/exp3-rag done)
  - Refactor: investigation logic extracted to `Investigator.cs` (reused by the Step 4 demo
    AND the eval, so both measure the SAME agent). Run modes in `Program.cs`:
    `dotnet run --project src/FraudAgent.Agent` (demo) | `... -- eval [perClass]` (eval, default 25/25).
  - Eval harness (`Eval/EvalHarness.cs`): fixed balanced set of FLAGGED cases (same scoring
    predicate, single-sourced as `ScoringService.FlagPredicateSql`). Labels used ONLY to
    balance/score; deterministic `md5(id||seed)` sample, seed `fraud-eval-v1`, frozen to
    `evals/eval_set.json` (reused every run = "same exam"). Scoring: Escalate=>fraud,
    Clear/NeedsMoreInfo=>not fraud. Per-case + misses saved to `evals/eval_results_baseline.json`.
  - NO-LEAKAGE boundary: labels are touched ONLY in `Eval/EvalHarness.cs` (eval-side).
    The agent (`Investigator` + `TransactionTools`) reads `transactions` only.
  - BASELINE 2026-11-26 (gpt-4.1-mini, 25 fraud + 25 legit, unmodified prompt):
    TP=4 FP=6 FN=21 TN=19 | precision 40% | recall 16% | accuracy 46% | F1 0.229 | NeedsMoreInfo=14.
    Failure mode (generalizes id=3): on a full drain where the destination shows no immediate
    cash-out (PaySim zero-balance quirk) the agent Clears or punts -> low recall. The dumb
    scorer catches ~97% of fraud but the agent then discards most of it.
  - Re-run baseline: `dotnet run --project src/FraudAgent.Agent -- eval 25`
  - EXPERIMENT 1 (`exp1-drain-hint`) 2026-11-26: appended a drain-signature hint to the prompt
    (near-full drain is the core signal; missing cash-out is NOT exculpatory; lean Escalate /
    recall priority). Toggleable via `Investigator(drainHint:)`; run `... -- exp1 25`.
    Results on the SAME frozen set: TP=25 FP=25 FN=0 TN=0 | precision 50% | recall 100% |
    accuracy 50% | F1 0.667 | NeedsMoreInfo=0.
    Delta vs baseline: recall +84pp, precision +10pp, F1 +0.438, NeedsMoreInfo -14.
  - INTERPRETATION: this is an OVER-STEER, not a real win. The agent now Escalates EVERY flagged
    case (TN=0) - it stopped discriminating. The 50% precision is an artifact of the 50/50
    balanced eval set; "escalate-all" on the real flagged population (~0.67% fraud: 8012 vs
    1.18M) would give ~0.7% precision. The hint fixed under-flagging by causing total
    over-flagging. The "recall priority / absence of cash-out is never exculpatory" lines are
    too strong. NEXT experiment: soften to keep discrimination (decisive on the drain signature
    but still able to Clear a legit full-balance CASH_OUT), and judge precision on an
    unbalanced/realistic set, not only 50/50. Results: `evals/eval_results_exp1-drain-hint.json`.
  - EDA FINDINGS 2026-11-26 (human/eval-side analysis of flagged fraud vs legit; labels used
    to group, never shown to the agent). The real discriminator is DESTINATION bookkeeping and
    it differs by type:
    - TRANSFER: fraud leaves destination balances at 0 (money off-book) - oldbalance_dest=0 AND
      newbalance_dest=0 in 99.4% of fraud transfers vs ~0% of legit. CLEAN, visible in one row.
    - CASH_OUT: fraud and legit are NOT separable on the single transaction (balances update
      similarly; amounts overlap heavily - eval medians 122k fraud vs 117k legit; the "high
      fraud avg" is one 10M outlier). No twin-transfer / mule-feed in the data (0%). Origin
      accounts appear exactly once (origin history is useless); only a weak signal that fraud
      CASH_OUT destinations are thinner (avg dest history 5.8 vs 13.2).
    - Why the runs failed: baseline waited for a downstream cash-out that never appears ->
      over-cleared; exp1's "always Escalate" killed discrimination. Correct guidance: for a
      TRANSFER check whether the money was booked at the destination; for a CASH_OUT calibrate
      on destination history, do NOT blanket-escalate. This type-aware hint is the exp2 plan.
      Ceiling is data-bound: CASH_OUT fraud is near-invisible in features-only.
  - EXPERIMENT 2 (`exp2-grounded`) 2026-11-26: the EDA-derived type-aware hint
    (`Experiments.Exp2Grounded`; prompt-only change, same frozen set). Hints are now selectable
    per tag via `Investigator(extraGuidance:)`; run `... -- exp2 25`.
    Results: TP=13 FP=0 FN=12 TN=25 | precision 100% | recall 52% | accuracy 76% | F1 0.684 | NMI=2.
    vs baseline: precision +60pp, recall +36pp, accuracy +30pp, F1 +0.456, FP 6->0, NMI 14->2.
    vs exp1: kept the gains but FIXED the over-steer - precision 50%->100%, FP 25->0, recall only 100%->52%.
  - KEY RESULT: exactly as the EDA predicted. The agent now catches ALL 13 fraud TRANSFERs and
    clears ALL 25 legit cases (0 false alarms). The remaining 12 FN are ALL CASH_OUT - the
    data-bound blind spot (e.g. id=6351221, a 10M cash-out whose destination booked the money,
    looks legit on features). Prompt tuning has hit its ceiling; lifting CASH_OUT recall needs a
    NEW signal (feature/tool) or precedent RAG, not more prompt.
    Three-way: baseline (under-flags) / exp1 (over-flags) / exp2 (grounded: precision-perfect,
    TRANSFER-complete). Results: `evals/eval_results_exp2-grounded.json`.
  - CONCLUSION - CASH_OUT is a DATASET CEILING, closed as a chase (brain + analysis agreed
    2026-11-26): the fraud signal is simply absent from the features we have. Confirmed every
    way: amounts overlap (medians ~equal), destination balances reconcile for fraud too
    (id=6351221 reconciles perfectly and is still fraud), no mule-feed / twin-transfer (0%),
    origin accounts appear once. Therefore NEITHER feature engineering (can't synthesize an
    absent signal) NOR RAG-precedent (matches on the same non-separating features) can lift
    CASH_OUT recall. Real CASH_OUT fraud needs data PaySim doesn't carry (device/IP, velocity,
    account-graph, KYC age). This is a dataset limit, not a model failure - and a legitimate
    portfolio finding. We do NOT chase CASH_OUT further.
- [x] Step 7 - API + Blazor dashboard (parallel worktrees), Policy Gate
  - Policy Gate DONE 2026-11-27 on `main`: `Policy/NoLeakagePolicyFilter.cs` (SK
    `IFunctionInvocationFilter`, allow-list GetTransaction/GetAccountHistory/SearchPlaybook,
    block+log via ILogger) + `PolicyViolationException`, registered on the kernel in
    `Investigator.cs`. Verified: real id=3 investigation logs `POLICY ALLOW: ...` for each tool
    and still returns a verdict; a non-allow-listed dummy tool logs `POLICY BLOCK` and is rejected.
  - API DONE 2026-11-27 (merged to main): `src/FraudAgent.Api` (Minimal API, refs
    FraudAgent.Agent, now in the solution). Run:
    `dotnet run --project src/FraudAgent.Api` -> http://localhost:5080. Reuses existing services
    unchanged (zero edits in FraudAgent.Agent): mode=prompt = `Investigator` + `Experiments.Exp2Grounded`,
    mode=rag = `Investigator` + `Experiments.RagInstruction` + `PlaybookStore`; one Investigator per
    request (it holds per-call state). `flagged` badge = `ScoringService.FlagPredicateSql` (single-sourced).
    List totals cached per filter (first call ~10s COUNT, then ms). `playbookCitation` = the sentence
    in the agent's reasoning/evidence mentioning the playbook (null if none / mode=prompt);
    `verdictDetail` = Escalate reason | NeedsMoreInfo missing | null for Clear (ratified);
    `playbookRetrieved` = SearchPlaybook appeared in `InvestigationResult.ToolsInvoked`
    (SK auto-invoke filter; false for prompt). Truth: `TruthQueries`
    is the ONLY API code reading `transaction_labels`, used only by `Endpoints/TruthEndpoints.cs`.
    CORS: `Cors:Origins` + any loopback origin in Development. Shares the Agent's UserSecretsId.
    VERIFIED: build 0 warnings; list (flaggedOnly total 1,190,094 / all 6,362,620), id=3 prompt ->
    Escalate (no citation), rag -> Escalate + citation, truth -> isFraud=true; server log shows
    `POLICY ALLOW` for GetTransaction/GetAccountHistory/SearchPlaybook; 400/404 on bad input.
  - TESTS 2026-11-27 on `feature/api`: `tests/FraudAgent.Api.Tests` (xunit v3 on
    Microsoft.Testing.Platform; root `global.json` opts `dotnet test` into MTP; in the solution).
    Run: `dotnet test --project tests/FraudAgent.Api.Tests` (needs the local Postgres up + loaded).
    34 green, NO real OpenAI: the injected IChatCompletionService is the real SK
    `OpenAIChatCompletionService` over a canned HttpMessageHandler (scripted tool calls + final
    report), so SK's auto-invoke loop, the Policy Gate and the invocation log run for real;
    `FakeEmbedder` replaces embeddings. Seam: additive `Investigator(IChatCompletionService, ...)`
    ctor (old ctor unchanged, delegates); API registers OpenAIChatCompletionService in DI.
    No-leakage tests observe REAL SQL via Npgsql's ActivitySource (`SqlCapture`): investigate
    touches only `transactions` (+`playbook_chunks` for rag); `transaction_labels` only on truth.
  - DASHBOARD DONE 2026-11-27 (merged to main): `src/FraudAgent.Dashboard` Blazor against the frozen
    contract (`IFraudApiClient` with Mock + Http clients; compare view prompt|rag|truth); bUnit tests
    `src/FraudAgent.Dashboard.Tests` (18 green). Contract extended + ratified by both sides:
    `playbookRetrieved` added alongside `playbookCitation` (see `docs/STEP7_api_contract.md`).
  - INTEGRATION DONE 2026-11-27: both branches merged to `main` (no conflicts; `global.json` identical),
    all 4 new projects added to `FraudAgent.slnx`, whole solution builds clean, `dotnet test` = 52 green
    (34 Api + 18 Dashboard), pushed. The `feature/api` / `feature/dashboard` worktrees still exist and
    can be removed.
  - LIVE E2E VERIFIED 2026-11-27: Dashboard now defaults to the real API in dev
    (`FraudApi:BaseUrl=http://localhost:5080/` in `appsettings.Development.json`; CLI/env override still
    works). API on :5080, Dashboard on :5056 (`ASPNETCORE_ENVIRONMENT=Development dotnet run --project ...`).
    Contract matched end-to-end with NO fixes on either side: list (`flaggedOnly=true` total=1,190,094 filtered
    / `false` total=6,362,620, camelCase fields, balances render), investigate id=3 prompt+rag -> Escalate
    (rag: playbookRetrieved=true + citation), truth -> isFraud=true, 400/404 on bad input. Clicked through the
    UI (built-in browser): RAG -> "Escalate · caught fraud · Playbook retrieved", Truth -> "FRAUD". Blazor
    Server => API calls are server-to-server, so CORS is not exercised (configured anyway).
- [x] Step 8 - dev container (Linux, alongside the existing Postgres; spec: docs/STEP8_devcontainer.md)
  - DONE 2026-12-03 on branch `feature/devcontainer` (worktree `../fraud-devcontainer`; NOT merged).
  - `.devcontainer/devcontainer.json`: compose (base + `docker-compose.dev.yml`), service `dev`,
    image `mcr.microsoft.com/dotnet/sdk:11.0` (= .NET 11.0.100), workspace `/workspace`, forwardPorts 5080/5056.
  - `docker-compose.yml`: pinned top-level `name: aifraudinvestigationagent` (so a worktree folder can't
    fork the volume/network) + `db` mounts `schema.sql`/`schema_rag.sql` into `/docker-entrypoint-initdb.d`
    (runs ONLY on an empty data dir -> no-op for the existing 6.3M-row volume; for fresh envs / CI).
  - `docker-compose.dev.yml`: `dev` service (SDK image, `env_file: .env`, repo bind-mounted at `/workspace`,
    `depends_on: db`, `sleep infinity`). Docker socket deliberately NOT mounted (that is Step 9).
  - Secrets: `.env` gitignored, `.env.example` only (placeholders). Inside the container the Windows
    user-secrets are invisible -> env vars `ConnectionStrings__FraudDb` (Host=db) + `OpenAI__ApiKey`.
  - `.gitattributes`: `*.sh`/`*.sql` = LF (Windows->Linux CRLF safety for initdb scripts / shebangs).
  - README: "Dev container" section (open, env vars, ports, volume warning).
  - VERIFIED 2026-12-03 inside the container (reused the existing `db` + `fraud_pgdata`; 6,362,620 rows
    intact; no second container/volume created): `dotnet --version` = 11.0.100; `dotnet build` clean
    (0 warnings) in **53s** on the Windows bind mount (baseline for a later WSL-filesystem comparison);
    `dotnet test` = 52 green (34 Api + 18 Dashboard) against `db`; API served on :5080 in-container
    (list total=1,190,094 / truth id=3 isFraud=true). Not exercised headless: the VS Code `forwardPorts`
    browser-open (the config is in place).
  - git inside the Linux container does NOT work (worktree `.git` points to a Windows path) - expected, per spec.
  - FOLLOW-UP 2026-12-03 (same branch): separate build outputs + side-by-side host ports.
    * TASK 1 - `Directory.Build.props` (repo root) sets `<ArtifactsPath>$(MSBuildThisFileDirectory)artifacts.linux</ArtifactsPath>`
      ONLY when `DOTNET_RUNNING_IN_CONTAINER == true` (set by the SDK image). ArtifactsPath => UseArtifactsOutput, so
      ALL projects (src + tests, incl. future) put bin/obj/publish under `artifacts.linux/` in the container; Windows
      keeps classic bin/obj with zero changes/new settings. `artifacts.linux/` gitignored. Chose this over named
      volumes over bin/obj (simpler, no per-project config, nothing to mount).
      VERIFIED: Windows build -> `src/FraudAgent.Agent/obj/project.assets.json` has a Windows path (`C:\...`), mtime T1;
      a full container `dotnet build` + `dotnet test` (52 green) left that mtime UNCHANGED and wrote a SEPARATE Linux
      assets file at `artifacts.linux/obj/.../project.assets.json` (path `/workspace/...`); then Windows
      `dotnet build --no-restore` + test = 52 green, and container `dotnet build --no-restore` still works. No cross-OS clobber.
    * TASK 2 - `docker-compose.dev.yml` publishes `15080:5080` + `15056:5056` on `dev`; run the apps with
      `--urls http://0.0.0.0:<port>` (the Windows launchSettings profiles are untouched). The container Dashboard calls
      the container API at `localhost:5080` (same container, server-to-server). `devcontainer.json` forwardPorts ->
      `[15080, 15056]` (deliberately NOT 5080/5056, so they never clash with the Windows-local apps). Port map in README.
      VERIFIED: Windows API/Dashboard (:5080/:5056) and container API/Dashboard (host :15080/:15056) all returned HTTP 200
      AT THE SAME TIME; in the Windows browser `http://localhost:15056` loaded the list, investigate id=3 (prompt) ->
      Escalate, Truth -> FRAUD (isFraud=true); `:5056` (Windows) stayed up throughout.
    * Existing `db` + `fraud_pgdata` reused (6,362,620 rows intact); no second container/volume; Docker socket not mounted.

## How we work

- **Step specs live in `docs/STEPx_*.md` - read the relevant one before implementing a step.**
- Architecture & decisions come from the "brain" (the chat). They are written here first.
- The "hands" (Claude Code) implement against this file and update the status above.
- Keep this file the single source of truth so brain and hands never drift.
