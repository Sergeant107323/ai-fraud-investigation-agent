# Step 10 - Coding agent ("hands") inside the dev container

## Why / Intent

Step 8 isolated the APPLICATION (build / test / run in Linux). This step isolates the
CODING AGENT itself: Claude Code ("hands") must run INSIDE the dev container, so that it
cannot see or touch:

- host secrets (`~/.ssh`, cloud credentials, Windows user-secrets, browser data);
- host system folders and the rest of the Windows user profile;
- WRITE access to the 6.3M-row database (`fraud_pgdata`) - a mistake must not cost a
  ~350s reload. The agent may READ the whole database, labels included, for analysis
  (read-only role, decision 4b).

If an implementation choice does not clearly serve this intent - stop and ask.

## Non-goals

- The tool-execution sandbox for the fraud agent itself (Step 12).
- The cloud factory (GitHub Actions + `@claude`) - later.
- Changing Sergei's own dev-container mode from Step 8 (bind mount, full DB, live
  Dashboard on 15080/15056). That mode stays as is; this step ADDS an agent mode.

## Prerequisite

Step 9 merged: its committed seed (`tests/.../Seed/seed.sql` or wherever it landed) and the
`ConnectionStrings__FraudDb` fallback in `ApiFixture` are reused here.

## Key decisions (from the brain)

1. **Claude Code inside the container** via the official Dev Container Feature
   `ghcr.io/anthropics/devcontainer-features/claude-code`. Sessions are opened from
   VS Code ("Reopen in Container" -> Claude Code panel or `claude` in the terminal).
2. **Non-root user** for the agent (required for unattended mode; the CLI refuses
   `--dangerously-skip-permissions` as root). Do not use unattended mode by default -
   normal permission prompts stay on.
3. **Separate clone inside the container** (named volume or container filesystem), NOT the
   Windows bind mount and NOT a git worktree. Git works natively (Linux paths), builds are
   faster. Push uses a **fine-grained GitHub token scoped to this repository only**
   (Contents + Pull requests, short expiry), passed as an env var. Results reach Sergei
   only through PRs.
4. **Two databases for the agent:**
   - **4a. `db-test` (read-write, for tests):** a separate Postgres/pgvector service seeded
     from the Step 9 seed (schema + seed via initdb, throw-away). The agent's
     `ConnectionStrings__FraudDb` (used by the tests) points at `db-test`.
   - **4b. Main `db` (READ-ONLY, whole database):** the agent may query all 6.3M rows for
     investigation and analysis (testing hypotheses, comparing theories, EDA like the
     Step 6 CASH_OUT analysis), through a dedicated role, e.g. `fraud_ro`:
     - `CONNECT` on the database, `USAGE` on the schema, `SELECT` on ALL tables, including
       `transactions`, `transaction_labels` and `playbook_chunks`; grant SELECT on future
       tables too (`ALTER DEFAULT PRIVILEGES ... GRANT SELECT`);
     - no INSERT / UPDATE / DELETE / TRUNCATE / DDL, no ownership, no superuser;
     - `ALTER ROLE fraud_ro SET statement_timeout = '30s'` and a small `CONNECTION LIMIT`,
       so a heavy query on 6.3M rows cannot hog the DB (Sergei can raise the timeout for a
       session when a longer analysis is intended);
     - exposed to the agent as a separate env var (e.g. `ConnectionStrings__FraudDbReadOnly`),
       never as `ConnectionStrings__FraudDb` (tests must keep hitting `db-test`).
   - The owner credentials (`fraud/fraud`) NEVER appear in the agent container.
   - The role is created by an idempotent script (e.g. `scripts/create_readonly_role.sql`),
     run once by Sergei with owner rights; the `fraud_ro` password comes from an env var /
     `.env`, never committed.
   - **Labels guardrails (no-leakage still holds for the fraud agent):**
     - reading labels is ANALYSIS only (eval-side, like `Eval/EvalHarness.cs` and the Step 6
       EDA). Labels must never flow into the fraud agent's runtime code path - its tools,
       prompts, `Investigator`, playbook. Enforced by the existing no-leakage tests (CI),
       the Policy Gate and PR review;
     - do not tune prompts / heuristics on the frozen eval-set ids (`evals/eval_set.json`):
       analysis that shapes the agent uses rows outside the eval set, otherwise the evals
       measure overfitting, not quality;
     - analysis queries and findings go into the PR / `docs/`, so Sergei sees what was read
       and concluded.
5. **No host secrets in the agent container**: no `~/.ssh`, no cloud credential files, no
   Windows user-secrets, NO OpenAI key (tests use the faked LLM; evals are run by Sergei).
6. **Persist Claude Code login/settings**: named volume for `~/.claude` +
   `CLAUDE_CONFIG_DIR` pointing at it (per the Claude Code dev-container docs).
7. **Restrict network egress**: allow only what the agent needs (Anthropic API/auth,
   GitHub, NuGet, the .NET SDK feeds, container registries if required). Use Anthropic's
   reference `init-firewall.sh` as the starting point (needs `NET_ADMIN`/`NET_RAW`).
8. **No Docker socket** in the agent container (Testcontainers is not used there - the
   Step 9 env-var fallback to `db-test` is).

## Deliverables

1. Agent dev-container config (e.g. `.devcontainer/agent/devcontainer.json` + Dockerfile or
   compose service) implementing decisions 1-8, alongside the existing Step 8 config.
2. `db-test` service + network layout (agent reaches `db-test` read-write and the main `db`
   only as `fraud_ro`).
3. `scripts/create_readonly_role.sql` (idempotent) + documented one-time command.
4. Firewall script + documented allowlist.
5. README section "Agent dev container": what is isolated from what, how to open a session,
   how to create the scoped token, how to create the read-only role, how to reset `db-test`.
6. CLAUDE.md: Step 10 status; "How we work": hands run in the agent container by default;
   the labels guardrails from decision 4.

## Verification (report each; negative checks are mandatory)

1. Inside the agent container: `claude` starts (non-root), clone builds, `dotnet test` green
   against `db-test`.
2. The agent can create a branch, commit, push and open a PR with the scoped token.
3. As `fraud_ro`: `SELECT COUNT(*) FROM transactions` = 6,362,620 and
   `SELECT COUNT(*) FROM transaction_labels WHERE is_fraud` = 8,213 both work.
4. NEGATIVE (`fraud_ro`): `INSERT`, `UPDATE`, `DELETE`, `TRUNCATE`, `CREATE TABLE`,
   `DROP` fail with permission denied; a query exceeding the timeout is cancelled.
5. NEGATIVE: the owner credentials are not present in the agent container (`env`, files).
6. NEGATIVE: no Windows drive or host home is visible (`ls /mnt`, search for `.ssh`).
7. NEGATIVE: a request to a non-allowlisted domain fails (e.g. `curl https://example.com`).
8. NEGATIVE: no OpenAI key and no Docker socket in the agent container (`env`, `ls /var/run`).
9. `~/.claude` login survives a container rebuild.
10. Sergei's Step 8 mode still works unchanged (15080/15056, full DB, owner rights).
11. The no-leakage tests still pass (labels never reachable from the fraud agent's runtime).

## Known limits (record honestly in README)

- A dev container is not a complete security boundary: anything inside it (including the
  Claude Code credentials in `~/.claude`, the scoped GitHub token and the `fraud_ro`
  password) could be exfiltrated if the agent is manipulated - hence scoped/short-lived
  tokens, a read-only DB role and egress restriction.
- Read-only means the agent can READ everything, labels included; accepted on purpose for
  analysis (PaySim is synthetic, no personal data). The risk that remains is a human-loop
  leak (tuning on labels) - covered by the guardrails in decision 4.
- The Claude desktop app's Code tab runs on the host (or WSL), not in this container;
  agent-mode sessions are opened from VS Code / the container terminal.

## Process notes

- Implemented on a branch via a PR (code/config change).
- Renumbering (sandbox Step 10 -> Step 12 in README, `docker-compose.dev.yml`, CLAUDE.md)
  is done in this step's PR, after Step 9 is merged.
