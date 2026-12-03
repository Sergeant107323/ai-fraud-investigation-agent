# Step 10 - Coding agent ("hands") inside the dev container

## Why / Intent

Step 8 isolated the APPLICATION (build / test / run in Linux). This step isolates the
CODING AGENT itself: Claude Code ("hands") must run INSIDE the dev container, so that it
cannot see or touch:

- host secrets (`~/.ssh`, cloud credentials, Windows user-secrets, browser data);
- host system folders and the rest of the Windows user profile;
- the 6.3M-row database (`fraud_pgdata`) - a mistake must not cost a ~350s reload.

If an implementation choice does not clearly serve this intent - stop and ask.

## Non-goals

- The tool-execution sandbox for the fraud agent itself (Step 11).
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
4. **Agent test database `db-test`**: a separate Postgres/pgvector service seeded from the
   Step 9 seed (schema + seed via initdb, throw-away, no named volume or a disposable one).
   The agent's `ConnectionStrings__FraudDb` points at `db-test`. The main `db`
   (`fraud_pgdata`) must NOT be reachable from the agent container (separate network or
   equivalent).
5. **No host secrets in the agent container**: no `~/.ssh`, no cloud credential files, no
   Windows user-secrets, NO OpenAI key (tests use the faked LLM; evals are not run by the
   agent).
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
2. `db-test` service + network layout (agent sees `db-test` only).
3. Firewall script + documented allowlist.
4. README section "Agent dev container": what is isolated from what, how to open a session,
   how to create the scoped token, how to reset `db-test`.
5. CLAUDE.md: Step 10 status; "How we work": hands run in the agent container by default.

## Verification (report each; negative checks are mandatory)

1. Inside the agent container: `claude` starts (non-root), clone builds, `dotnet test` green
   against `db-test`.
2. The agent can create a branch, commit, push and open a PR with the scoped token.
3. NEGATIVE: no Windows drive or host home is visible (`ls /mnt`, `ls /host*`, search for
   `.ssh`) - nothing from the host beyond what is intended.
4. NEGATIVE: the main `db` / `fraud_pgdata` is unreachable from the agent container
   (connection to `db:5432` fails).
5. NEGATIVE: a request to a non-allowlisted domain fails (e.g. `curl https://example.com`).
6. NEGATIVE: no OpenAI key and no Docker socket in the agent container (`env`, `ls /var/run`).
7. `~/.claude` login survives a container rebuild.
8. Sergei's Step 8 mode still works unchanged (15080/15056, full DB).

## Known limits (record honestly in README)

- A dev container is not a complete security boundary: anything inside it (including the
  Claude Code credentials in `~/.claude` and the scoped GitHub token) could be exfiltrated
  if the agent is manipulated - hence scoped/short-lived tokens and egress restriction.
- The Claude desktop app's Code tab runs on the host (or WSL), not in this container;
  agent-mode sessions are opened from VS Code / the container terminal.

## Process notes

- Implemented on a branch via a PR (code/config change).
- Renumbering (sandbox Step 10 -> Step 11 in README, `docker-compose.dev.yml`, CLAUDE.md)
  is done in this step's PR, after Step 9 is merged.
