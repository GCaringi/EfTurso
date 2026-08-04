#!/usr/bin/env bash
# ============================================================
# 01 — CRUD round-trip (Fase 0 DoD)
#
# CREATE TABLE -> INSERT -> SELECT -> DROP, all over /v2/pipeline.
#
# EXPECT:
#   Wire shape (verified): results[0] = { "type":"ok", "response":{ "type":"execute", "result":{...} } }
#   - CREATE: result.affected_row_count == 0
#   - INSERT: result.affected_row_count == 1,
#             result.last_insert_rowid is a STRING (int64-as-string rule)
#   - SELECT: result.rows contains one row with the inserted values
#   - DROP:   clean exit
# ============================================================
set -euo pipefail
DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=common.sh
source "${DIR}/common.sh"

TABLE="hrana_curl_test"

run() {
  local label="$1"
  local sql="$2"
  local want_rows="${3:-false}"
  echo "== $label =="
  BODY=$(python -c "
import json,sys
print(json.dumps({
  'baton': None,
  'requests': [{
    'type': 'execute',
    'stmt': {'sql': sys.argv[1], 'args': [], 'named_args': [], 'want_rows': sys.argv[2] == 'true'}
  }]
}))" "$sql" "$want_rows")
  echo "SQL: $sql"
  echo "Response:"
  pipeline "$BODY" | pp
  echo
}

run "CREATE TABLE"    "CREATE TABLE IF NOT EXISTS ${TABLE} (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, score REAL)"
run "INSERT row"      "INSERT INTO ${TABLE} (name, score) VALUES ('alpha', 3.5)"
run "SELECT rows"     "SELECT id, name, score FROM ${TABLE}" true
#run "DROP TABLE"      "DROP TABLE ${TABLE}"

echo "CRUD round-trip complete."
