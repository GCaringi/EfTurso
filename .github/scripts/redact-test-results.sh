#!/usr/bin/env bash
# Replaces the host of TURSO_URL with "redacted-host" in every file below the given directory.
#
# EF Core writes DbConnection.DataSource (the host) to its command log, and the official EF Core
# suites copy that log to the .trx files. GitHub masks secrets in the job log only, not in uploaded
# files, and anyone can download the artifacts of a public repository.
#
# Usage: TURSO_URL=... redact-test-results.sh <directory>
# Never prints the host. Fails when the host is still there, so that the upload can be skipped.
set -euo pipefail

directory=$1

host=${TURSO_URL:?TURSO_URL is not set}
host=${host#*://}
host=${host%%[/?#:]*}

if [ -z "$host" ]; then
  echo "TURSO_URL has no host." >&2
  exit 1
fi

if [ ! -d "$directory" ]; then
  echo "No test results to redact."
  exit 0
fi

# \Q...\E: the dots of the host are not wildcards. The host goes through the environment, so it is
# not part of a command line.
export REDACT_HOST=$host
find "$directory" -type f -exec perl -pi -e 's/\Q$ENV{REDACT_HOST}\E/redacted-host/gi' {} +

if grep -rqiF -- "$host" "$directory"; then
  echo "The database host is still in the test results." >&2
  exit 1
fi

echo "Test results redacted."
