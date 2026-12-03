# Step 8 (Day 1) - Dev container

## Goal

Run development of the whole solution inside a Linux dev container, next to the existing
`db` service, so that build, tests, API and Dashboard all work from inside the container.
Learning goal for Sergei: Linux/container fundamentals (processes, networking, filesystems,
debugging inside containers). Keep the setup minimal and readable - he will explore it by hand.

## Constraints (do not break)

- KEEP the existing named volume `fraud_pgdata` (6,362,620 rows already loaded).
  NEVER run `docker compose down -v` or anything that removes volumes.
- Keep the `db` service working for the current Windows workflow (port 5432 stays published).
- No secrets in git: `.env` must be gitignored; provide `.env.example` with placeholders only.
- NO-LEAKAGE rules from CLAUDE.md are unchanged.

## Context

- This is a SECOND environment, not a migration: the existing Windows workflow
  (local `dotnet run`, user-secrets) must keep working unchanged.
- Watch Windows -> Linux pitfalls: path case sensitivity (data/playbook files),
  CRLF line endings (add `.gitattributes` for `*.sh` / `*.sql`), file permissions and
  a non-root user inside the container.
- A later step - Step 10 (sandbox; was "Step 9" before CI was inserted as Step 9) - will add
  a sandboxed tool-execution container for the agent.
  Do NOT mount the Docker socket into `dev` now - that decision belongs to Step 10.

## Deliverables

1. `.devcontainer/devcontainer.json` using compose: a `dev` service on the same compose
   network as `db`, workspace mounted, .NET 11 SDK
   (first check `mcr.microsoft.com/dotnet/sdk:11.0`; verify `dotnet --info` shows 11.0.x).
2. Compose change (in `docker-compose.yml` or a separate `docker-compose.dev.yml`):
   `dev` service with `env_file: .env`.
3. `.env.example`:
   `ConnectionStrings__FraudDb=Host=db;Port=5432;Database=fraud;Username=fraud;Password=fraud`
   `OpenAI__ApiKey=<your-key>`
   (inside the container user-secrets from %APPDATA% are not visible - env vars replace them).
4. `forwardPorts`: 5080 (API), 5056 (Dashboard).
5. Mount `schema.sql` and `schema_rag.sql` into `/docker-entrypoint-initdb.d` of `db`
   (runs ONLY on an empty data dir - a no-op for the existing volume; for fresh envs / CI).
6. README: short "Dev container" section (how to open, env vars, ports, volume warning).

## Verification

- Inside the container: `dotnet build` clean, `dotnet test` = 52 green against `db`.
- API inside the container on :5080, Dashboard on :5056, opened from the Windows browser.
- Record `dotnet build` time on the Windows bind mount (baseline for a later WSL-filesystem comparison).
- Update the CLAUDE.md status with Step 8 and the verified results.
