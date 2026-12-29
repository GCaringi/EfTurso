#!/usr/bin/env bash
# Prints the curated part of the GitHub Release notes of one version, taken from its CHANGELOG.md
# section. The Release workflow puts it above the list of pull requests that GitHub generates.
#
#   release-notes.sh <version|tag> [changelog]     e.g. release-notes.sh v0.0.6-alpha
#
# The notes are: a "Breaking changes" call-out (when a top-level entry of the section contains
# "**Breaking" or "a breaking change"; it lists the issues those entries name), the section itself
# and the NuGet packages. The compare link comes with the generated list ("Full Changelog").
# Fails when the version has no section or the section is empty, so a release cannot be published
# without curated notes.
set -euo pipefail

if [ $# -lt 1 ] || [ -z "$1" ]; then
  echo "usage: $0 <version|tag> [changelog]" >&2
  exit 2
fi

version=${1#v}
changelog=${2:-CHANGELOG.md}

# From the "## [<version>]" heading (excluded) to the next version heading or the link definitions.
# index() compares literally: dots in the version are not wildcards.
section=$(awk -v heading="## [$version]" '
  { sub(/\r$/, "") }
  found && (/^## / || /^\[[^]]+\]: /) { exit }
  found { print }
  index($0, heading) == 1 { found = 1 }
' "$changelog")

if ! printf '%s\n' "$section" | grep -q '^ *- '; then
  echo "error: $changelog has no entries under '## [$version]'." >&2
  exit 1
fi

breaking=$(printf '%s\n' "$section" | grep -E '^- .*(\*\*Breaking|a breaking change)' || true)

if [ -n "$breaking" ]; then
  issues=$(printf '%s\n' "$breaking" | grep -oE '#[0-9]+' | sort -t'#' -k2 -n -u | paste -sd' ' - || true)
  printf '> [!WARNING]\n> **Breaking changes** in this version'
  if [ -n "$issues" ]; then
    printf ' (%s)' "${issues// /, }"
  fi
  printf ': see the entries marked as breaking below.\n\n'
fi

# Command substitution already drops the trailing blank lines; sed drops the leading ones.
printf '%s\n' "$section" | sed '/./,$!d'

printf '\n---\n\n'
printf '**NuGet**: [EfTurso %s](https://www.nuget.org/packages/EfTurso/%s) · ' "$version" "$version"
printf '[EfTurso.Database %s](https://www.nuget.org/packages/EfTurso.Database/%s) · ' "$version" "$version"
printf '[EfTurso.Client %s](https://www.nuget.org/packages/EfTurso.Client/%s)\n\n' "$version" "$version"
