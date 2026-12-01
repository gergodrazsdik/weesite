#!/bin/sh
# Apply infra/app for one environment with its apply identity.
# Usage: scripts/infra-apply.sh <test|prod> <plan-dir> <present|missing>
#
# The third argument is what the plan job found (infra-plan.sh's state=).
# present: applies <plan-dir>/<env>.tfplan, the saved plan from the plan
# job, and fails without it. OpenTofu refuses a plan whose state has changed
# since, so what was reviewed is what gets applied. missing: the environment
# had no state yet, so the read-only plan identity couldn't plan; it plans
# here with the state lock (scripts/infra-plan.sh --lock, policy and Checkov
# included) and applies that. It never plans for itself in the first case
# (T-0177).
#
# The apply output names resources with their IDs and values, so it goes
# to a file; only the "Apply complete" line is printed. Errors still reach
# the log through stderr.
set -eu

if [ "$#" -ne 3 ]; then
  echo "usage: $0 <test|prod> <plan-dir> <present|missing>" >&2
  exit 2
fi
env=$1
mkdir -p "$2"
dir=$(cd "$2" && pwd)
state=$3
root=infra/app

TF_VAR_environment=$env
export TF_VAR_environment

case $state in
  present)
    if [ ! -f "$dir/$env.tfplan" ]; then
      echo "infra-apply: $env: the saved plan is missing; refusing to apply anything else" >&2
      exit 1
    fi
    echo "infra-apply: $env: init" >&2
    tofu -chdir="$root" init -input=false -no-color -lockfile=readonly -reconfigure >/dev/null
    ;;
  missing)
    if [ -f "$dir/$env.tfplan" ]; then
      echo "infra-apply: $env: a saved plan, but the plan job found no state; refusing" >&2
      exit 1
    fi
    echo "infra-apply: $env: no state yet; planning with the lock" >&2
    scripts/infra-plan.sh "$env" "$dir" --lock >/dev/null
    ;;
  *)
    echo "infra-apply: $env: unknown state '$state' (present or missing)" >&2
    exit 2
    ;;
esac
plan="$dir/$env.tfplan"

echo "infra-apply: $env: apply" >&2
if ! tofu -chdir="$root" apply -input=false -no-color "$plan" >"$dir/$env.apply.log"; then
  echo "infra-apply: $env: apply failed" >&2
  exit 1
fi
grep -E '^Apply complete!' "$dir/$env.apply.log" || echo "Apply complete."

# Prod's DNS records, for the domain's DNS host (T-0240): public by nature, and needed before the
# domain is set (docs/deploy.md, "Custom domain"). Test takes no domain.
if [ "$env" = prod ]; then
  records=$(tofu -chdir="$root" output -json dns_records 2>/dev/null |
    jq -r 'to_entries[] | "| `\(.key)` | \(.value.type) | `\(.value.value)` |"' || true)
  if [ -n "$records" ]; then
    printf '\nRecords the domain needs at its DNS host (names relative to the domain):\n\n'
    printf '| Name | Type | Value |\n| --- | --- | --- |\n%s\n' "$records"
  fi
fi
