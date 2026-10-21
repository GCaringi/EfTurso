#!/usr/bin/env bash
# Reads changed file paths (one per line) on stdin and prints "true" when at least one of them is
# not documentation, "false" otherwise. An empty list prints "true": when the changes cannot be
# determined, run the tests.
#
# Documentation (does not need the test jobs): *.md, LICENSE, assets/, issue templates and the PR
# template. Everything else (src/, test/, *.csproj, Directory.Build.props, docker-compose.yml,
# .github/workflows/ ...) counts as code.
set -euo pipefail

files=$(cat)

if [ -z "$files" ]; then
  echo true
  exit 0
fi

if printf '%s\n' "$files" \
  | grep -Evq '^(.*\.md|LICENSE|assets/.*|\.github/ISSUE_TEMPLATE/.*|\.github/pull_request_template\.md)$'; then
  echo true
else
  echo false
fi
