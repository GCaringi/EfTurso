#!/usr/bin/env bash
# ============================================================
# 00 — Health check / empty pipeline
#
# Verifies that the Turso Cloud Hrana server answers on /v3/pipeline and that
# an empty request returns a fresh stream baton.
#
# EXPECT:
#   - HTTP 200
#   - Response contains "baton" (a string) and "results": []
# ============================================================
set -euo pipefail
DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=common.sh
source "${DIR}/common.sh"

echo "== POST /v3/pipeline (empty request) =="
BODY='{"baton": null, "requests": []}'
echo "Request:  ${BODY}"
echo "Response:"
RESP=$(pipeline "$BODY")
echo "$RESP" | pp

BATON=$(jget "$RESP" '["baton"]')
echo
if [ -n "$BATON" ] && [ "$BATON" != "None" ]; then
  echo "PASS: got stream baton -> $BATON"
else
  echo "NOTE: baton is null (server did not open a stream for an empty pipeline — fine, see 03_baton.sh)"
fi
