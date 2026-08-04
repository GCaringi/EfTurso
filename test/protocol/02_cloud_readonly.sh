#!/usr/bin/env bash
# ============================================================
# 02 — Turso Cloud read-only smoke test (zero writes)
#
# Verifies HTTP connectivity + auth against a Turso Cloud
# database over Hrana /v2/pipeline. Requires TURSO_URL and
# TURSO_TOKEN in test/protocol/.env (or the environment).
#
# EXPECT:
#   - HTTP 200 on every request (401 = bad token, 404 = wrong URL)
#   - Health:    response contains "baton" and "results": []
#   - users table: one or more rows with the real data
#     (int64 id arrives as JSON string "1", text name as {"type":"text",...})
#   - sqlite_version(): one row with the libSQL SQLite version
# ============================================================
set -euo pipefail
DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=common.sh
source "${DIR}/common.sh"

if [ -z "${TURSO_URL:-}" ] || [ -z "${TURSO_TOKEN:-}" ]; then
  echo "ERROR: TURSO_URL and TURSO_TOKEN must be set." >&2
  echo "Fill in test/protocol/.env (see .env.example)." >&2
  exit 1
fi

echo "Target: ${TURSO_URL}/v2/pipeline (Turso Cloud)"

# POST a pipeline body and print label + HTTP status + pretty-printed body.
request() {
  local label="$1"
  local body="$2"
  local out status
  out=$(mktemp)
  status=$(curl -sS -o "$out" -w '%{http_code}' -X POST "${TURSO_URL}/v2/pipeline" \
    -H 'Content-Type: application/json' \
    ${AUTH_HEADER[@]+"${AUTH_HEADER[@]}"} \
    -d "$body")
  echo "== $label =="
  echo "HTTP $status"
  cat "$out" | pp
  rm -f "$out"
  echo
}

request "Health (empty pipeline)" '{"baton": null, "requests": []}'
request "SELECT 1" '{"baton": null, "requests": [{"type": "execute", "stmt": {"sql": "SELECT * FROM users", "args": [], "named_args": [], "want_rows": true}}]}'
request "SELECT sqlite_version()" '{"baton": null, "requests": [{"type": "execute", "stmt": {"sql": "SELECT sqlite_version() AS v", "args": [], "named_args": [], "want_rows": true}}]}'

echo "Read-only smoke test complete."
