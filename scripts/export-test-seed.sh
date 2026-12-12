#!/usr/bin/env bash
# Regenerates tests/FraudAgent.Api.Tests/Seed/seed.sql from the local fraud-agent-db container.
# Read-only against the database (SELECTs only). Usage: bash scripts/export-test-seed.sh
set -euo pipefail
cd "$(dirname "$0")/.."

OUT=tests/FraudAgent.Api.Tests/Seed/seed.sql
mkdir -p "$(dirname "$OUT")"

docker exec -i fraud-agent-db psql -U fraud -d fraud -X -q -At -v ON_ERROR_STOP=1 \
  < scripts/export_test_seed.sql > "$OUT"

echo "wrote $OUT: $(wc -c < "$OUT") bytes, $(wc -l < "$OUT") lines"
