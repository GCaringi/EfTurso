#!/usr/bin/env bash
# ============================================================
# Shared helpers for the Fase 0 Hrana protocol curl tests.
#
# Target: Turso Cloud only (no local sqld / Docker).
# Credentials come from .env (next to this script) or the
# environment: TURSO_URL + TURSO_TOKEN. Bearer auth is sent
# automatically when TURSO_TOKEN is non-empty.
# ============================================================

# Load optional .env from the test/protocol folder (gitignored).
ENV_FILE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/.env"
if [ -f "$ENV_FILE" ]; then
  set -a
  # shellcheck disable=SC1090
  source "$ENV_FILE"
  set +a
fi

# Turso Cloud URLs from the dashboard use the libsql:// scheme, but the Hrana
# HTTP endpoint only accepts https://. Normalize at load time.
if [ -n "${TURSO_URL:-}" ]; then
  TURSO_URL="${TURSO_URL/#libsql:\/\//https:\/\/}"
fi

# Base URL: explicit BASE_URL override wins, else TURSO_URL (required).
BASE_URL="${BASE_URL:-${TURSO_URL:-}}"
if [ -z "${BASE_URL}" ]; then
  echo "ERROR: TURSO_URL is required — fill in test/protocol/.env (see .env.example)." >&2
  exit 1
fi

# Bearer token for Turso Cloud (no header when empty).
AUTH_HEADER=()
if [ -n "${TURSO_TOKEN:-}" ]; then
  AUTH_HEADER=(-H "Authorization: Bearer ${TURSO_TOKEN}")
fi

# Pretty-print JSON from stdin (falls back to raw output if python is missing)
pp() {
  python -m json.tool 2>/dev/null || cat
}

# POST a raw Hrana v3 pipeline body to /v3/pipeline and echo the raw response.
# Usage: pipeline '<request-json>'
pipeline() {
  local body="$1"
  curl -sS -X POST "${BASE_URL}/v3/pipeline" \
    -H 'Content-Type: application/json' \
    ${AUTH_HEADER[@]+"${AUTH_HEADER[@]}"} \
    -d "$body"
}

# Extract a JSON field from a raw response string.
# Usage: jget '<json>' '.baton'
jget() {
  local json="$1"
  local path="$2"
  python -c "import json,sys; print(json.loads(sys.argv[1])$path)" "$json" 2>/dev/null
}
