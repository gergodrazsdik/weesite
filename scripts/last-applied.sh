#!/bin/sh
# Print the commit the last successful infra-apply run covered, if it's an
# ancestor of <head-sha>; print nothing otherwise (then everything is checked).
# Usage: scripts/last-applied.sh <head-sha>
#
# infra-apply compares against this rather than the push's `before` commit
# (F-0048): `just merge-stack` pushes one commit per PR, GitHub keeps only the
# newest waiting run of a concurrency group and cancels the others, so a run
# for an earlier commit may never happen. Comparing with the last success
# covers every commit since, cancelled runs and failed applies included.
#
# A run counts only if it compared: its `changes` job's "Look for
# infrastructure changes" step ran (F-0314). A run that found nothing to apply
# counts, since it checked every commit up to its own. A run before the
# bootstrap, or on a branch that wasn't the default yet (a fork's `stable`
# before the switch), skips that step and ends as a success without checking
# anything, so it doesn't. The names are infra-apply.yml's: keep them in step.
# Needs GH_TOKEN with actions: read, GITHUB_REPOSITORY and GITHUB_REF_NAME.
set -eu

if [ "$#" -ne 1 ]; then
  echo "usage: $0 <head-sha>" >&2
  exit 2
fi
head=$1

# The run's own branch, the default one (T-0183); main outside a workflow.
# The newest successful runs first; if none of them compared, nothing.
runs=$(gh api "repos/$GITHUB_REPOSITORY/actions/workflows/infra-apply.yml/runs?branch=${GITHUB_REF_NAME:-main}&status=success&per_page=30" \
  --jq '.workflow_runs[] | "\(.id) \(.head_sha)"')

base=""
while read -r id sha; do
  [ -n "$id" ] || continue
  compared=$(gh api "repos/$GITHUB_REPOSITORY/actions/runs/$id/jobs" \
    --jq '[.jobs[] | select(.name == "changes") | .steps[] | select(.name == "Look for infrastructure changes" and .conclusion == "success")] | length')
  if [ "$compared" -gt 0 ]; then
    base=$sha
    break
  fi
done <<EOF
$runs
EOF

if [ -n "$base" ] && git cat-file -e "$base^{commit}" 2>/dev/null && git merge-base --is-ancestor "$base" "$head"; then
  echo "$base"
fi
