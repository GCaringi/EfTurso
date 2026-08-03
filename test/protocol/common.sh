#!/usr/bin/env bash
# ============================================================
# Shared helpers for the Fase 0 Hrana protocol curl tests.
# See README.md in this folder for how to run them.
# ============================================================

# Base URL of the local sqld instance (override via env: BASE_URL=...)
BASE_URL="${BASE_URL:-http://localhost:8080}"

# Pretty-print JSON from stdin (falls back to raw output if python is missing)
pp() {
  python -m json.tool 2>/dev/null || cat
}

# POST a raw Hrana v2 pipeline body to /v2/pipeline and echo the raw response.
# Usage: pipeline '<request-json>'
pipeline() {
  local body="$1"
  curl -sS -X POST "${BASE_URL}/v2/pipeline" \
    -H 'Content-Type: application/json' \
    -d "$body"
}

# Extract a JSON field from a raw response string.
# Usage: jget '<json>' '.baton'
jget() {
  local json="$1"
  local path="$2"
  python -c "import json,sys; print(json.loads(sys.argv[1])$path)" "$json" 2>/dev/null
}
