#!/usr/bin/env bash
# Checks that every EfTurso package in a folder depends on exactly its own version of EfTurso.Client, for example
# [10.0.0]. EfTurso uses internal members of EfTurso.Client, so any other version could fail at runtime (#170).
#
# Usage: check-package-dependency.sh <folder with the .nupkg files>
set -euo pipefail

folder=${1:?usage: check-package-dependency.sh <folder with the .nupkg files>}
checked=0

for package in "$folder"/EfTurso.[0-9]*.nupkg; do
  [ -e "$package" ] || continue
  nuspec=$(unzip -p "$package" EfTurso.nuspec)
  version=$(sed -nE 's|.*<version>(.*)</version>.*|\1|p' <<< "$nuspec")
  # One per target framework: all of them must be exact.
  dependencies=$(sed -nE 's|.*<dependency id="EfTurso\.Client" version="([^"]*)".*|\1|p' <<< "$nuspec" | sort -u)

  if [ -z "$version" ] || [ "$dependencies" != "[$version]" ]; then
    echo "$(basename "$package") must depend on EfTurso.Client [$version], but depends on '$dependencies'." >&2
    exit 1
  fi

  echo "$(basename "$package") depends on EfTurso.Client $dependencies"
  checked=$((checked + 1))
done

if [ "$checked" -eq 0 ]; then
  echo "No EfTurso package found in $folder." >&2
  exit 1
fi
