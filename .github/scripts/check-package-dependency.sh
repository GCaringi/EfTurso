#!/usr/bin/env bash
# Checks that the EfTurso packages in a folder depend on exactly their own version of each other, for example [10.0.0]:
# EfTurso on EfTurso.Data, EfTurso.Database on EfTurso.Database.Data, and both of these on EfTurso.Client. They use internal members of the package below, so any
# other version could fail at runtime (#170).
#
# Usage: check-package-dependency.sh <folder with the .nupkg files>
set -euo pipefail

folder=${1:?usage: check-package-dependency.sh <folder with the .nupkg files>}

# check <package> <the package it depends on>
check() {
  local checked=0 package nuspec version dependencies
  for package in "$folder/$1".[0-9]*.nupkg; do
    [ -e "$package" ] || continue
    nuspec=$(unzip -p "$package" "$1.nuspec")
    version=$(sed -nE 's|.*<version>(.*)</version>.*|\1|p' <<< "$nuspec")
    # One per target framework: all of them must be exact.
    dependencies=$(sed -nE "s|.*<dependency id=\"${2//./\\.}\" version=\"([^\"]*)\".*|\1|p" <<< "$nuspec" | sort -u)

    if [ -z "$version" ] || [ "$dependencies" != "[$version]" ]; then
      echo "$(basename "$package") must depend on $2 [$version], but depends on '$dependencies'." >&2
      exit 1
    fi

    echo "$(basename "$package") depends on $2 $dependencies"
    checked=$((checked + 1))
  done

  if [ "$checked" -eq 0 ]; then
    echo "No $1 package found in $folder." >&2
    exit 1
  fi
}

check EfTurso EfTurso.Data
check EfTurso.Data EfTurso.Client
check EfTurso.Database EfTurso.Database.Data
check EfTurso.Database.Data EfTurso.Client
