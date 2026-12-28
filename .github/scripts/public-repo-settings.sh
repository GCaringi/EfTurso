#!/usr/bin/env bash
# Applies the GitHub settings of the repository that are only available once it is public (#82):
# rulesets, environment restrictions, approval of workflows from forks, secret scanning and private
# vulnerability reporting.
#
#   bash .github/scripts/public-repo-settings.sh            # shows what it would do, changes nothing
#   bash .github/scripts/public-repo-settings.sh --apply    # applies the settings, then reads them back
#
# Needs the GitHub CLI, signed in as an administrator of the repository. It can be run again: a ruleset
# with the same name is updated, not duplicated. It never changes the visibility of the repository.
set -euo pipefail

REPO="${REPO:-GCaringi/EfTurso}"
APPLY=false
case "${1:-}" in
  "") ;;
  --apply) APPLY=true ;;
  *) echo "Usage: $0 [--apply]" >&2; exit 2 ;;
esac

step() { echo; echo "== $*"; }

# call METHOD PATH [JSON]: sends the request with --apply, prints it otherwise.
call() {
  local method=$1 path=$2 body=${3:-}
  if ! $APPLY; then
    echo "would send: $method $path"
    if [ -n "$body" ]; then echo "$body"; fi
    return
  fi
  if [ -n "$body" ]; then
    gh api --silent -X "$method" "$path" --input - <<<"$body"
  else
    gh api --silent -X "$method" "$path"
  fi
  echo "done: $method $path"
}

private=$(gh api "repos/$REPO" --jq .private)
echo "Repository: $REPO (private: $private)"
if [ "$private" = true ]; then
  if $APPLY; then
    echo "The repository is still private: GitHub refuses these settings on the free plan. Make it public first." >&2
    exit 1
  fi
  echo "Still private: --apply would stop here."
fi

# ruleset NAME JSON: creates the ruleset, or updates the one with the same name.
ruleset() {
  local name=$1 body=$2 id=""
  if [ "$private" != true ]; then
    id=$(gh api "repos/$REPO/rulesets" --jq ".[] | select(.name == \"$name\") | .id")
  fi
  if [ -n "$id" ]; then
    call PUT "repos/$REPO/rulesets/$id" "$body"
  else
    call POST "repos/$REPO/rulesets" "$body"
  fi
}

step "Branches: pull request and 'CI OK' required, no force push, no deletion"
# - No approval is required: a single maintainer cannot approve their own pull request.
# - Merge commits only: a squash would break the next merge from dev to dev-net11.
# - "CI OK" is the only required check, because it also passes for documentation-only changes. The docs
#   check does not run for every branch, so requiring it would block some merges forever.
# - 15368 is the id of GitHub Actions: no other app can report the check.
ruleset "Long-lived branches" '{
  "name": "Long-lived branches",
  "target": "branch",
  "enforcement": "active",
  "conditions": { "ref_name": {
    "include": ["refs/heads/master", "refs/heads/dev", "refs/heads/dev-net11", "refs/heads/stable-net11", "refs/heads/rc/*"],
    "exclude": [] } },
  "rules": [
    { "type": "deletion" },
    { "type": "non_fast_forward" },
    { "type": "pull_request", "parameters": {
      "required_approving_review_count": 0,
      "dismiss_stale_reviews_on_push": false,
      "require_code_owner_review": false,
      "require_last_push_approval": false,
      "required_review_thread_resolution": true,
      "allowed_merge_methods": ["merge"] } },
    { "type": "required_status_checks", "parameters": {
      "strict_required_status_checks_policy": false,
      "do_not_enforce_on_create": true,
      "required_status_checks": [{ "context": "CI OK", "integration_id": 15368 }] } }
  ]
}'

step "Release tags: a v* tag cannot be moved or deleted"
ruleset "Release tags" '{
  "name": "Release tags",
  "target": "tag",
  "enforcement": "active",
  "conditions": { "ref_name": { "include": ["refs/tags/v*"], "exclude": [] } },
  "rules": [{ "type": "deletion" }, { "type": "update" }]
}'

# allow ENVIRONMENT TYPE PATTERN: lets the branches or tags that match use the environment.
allow() {
  local environment=$1 type=$2 pattern=$3 path="repos/$REPO/environments/$1/deployment-branch-policies" found=""
  if $APPLY; then
    found=$(gh api "$path" --jq ".branch_policies[] | select(.name == \"$pattern\" and .type == \"$type\") | .id")
  fi
  if [ -n "$found" ]; then
    echo "already there: $environment allows $type $pattern"
  else
    call POST "$path" "{\"name\": \"$pattern\", \"type\": \"$type\"}"
  fi
}

step "Environment TURSO: rc/**, the dev branches (manual runs) and v* tags"
call PUT "repos/$REPO/environments/TURSO" \
  '{"deployment_branch_policy": {"protected_branches": false, "custom_branch_policies": true}}'
allow TURSO branch "rc/**"
allow TURSO branch "dev"
allow TURSO branch "dev-net11"
allow TURSO tag "v*"

step "Environment nuget: v* tags only, and the owner approves each publication"
owner_id=$(gh api "users/${REPO%%/*}" --jq .id)
call PUT "repos/$REPO/environments/nuget" \
  "{\"prevent_self_review\": false, \"reviewers\": [{\"type\": \"User\", \"id\": $owner_id}], \"deployment_branch_policy\": {\"protected_branches\": false, \"custom_branch_policies\": true}}"
allow nuget tag "v*"

step "Workflows of pull requests from forks wait for an approval"
call PUT "repos/$REPO/actions/permissions/fork-pr-contributor-approval" \
  '{"approval_policy": "all_external_contributors"}'

step "Secret scanning with push protection"
call PATCH "repos/$REPO" \
  '{"security_and_analysis": {"secret_scanning": {"status": "enabled"}, "secret_scanning_push_protection": {"status": "enabled"}}}'

step "Private vulnerability reporting"
call PUT "repos/$REPO/private-vulnerability-reporting"

if ! $APPLY; then
  echo
  echo "Nothing was changed. Run again with --apply once the repository is public."
  exit 0
fi

step "Settings as GitHub reports them now"
gh api "repos/$REPO/rulesets" --jq '.[] | "ruleset: \(.name) (\(.enforcement))"'
for environment in TURSO nuget; do
  gh api "repos/$REPO/environments/$environment" --jq '"environment \(.name): rules \([.protection_rules[].type])"'
  gh api "repos/$REPO/environments/$environment/deployment-branch-policies" --jq '.branch_policies[] | "  allows \(.type) \(.name)"'
done
gh api "repos/$REPO/actions/permissions/fork-pr-contributor-approval" --jq '"workflows from forks: \(.approval_policy)"'
gh api "repos/$REPO" --jq '.security_and_analysis | "secret scanning: \(.secret_scanning.status), push protection: \(.secret_scanning_push_protection.status)"'
gh api "repos/$REPO/private-vulnerability-reporting" --jq '"private vulnerability reporting: \(.enabled)"'
