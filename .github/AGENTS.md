# Agent instructions: .github/

Workflows, composite actions, rulesets and Dependabot. The rules in the root [AGENTS.md](../AGENTS.md) apply; these add to them.

- Actions are pinned to full SHAs (`just pin`); refer to in-repo actions with the self-repository syntax, `uses: $/.github/actions/<name>`, not `./`. `defaults.run.shell: bash` keeps `pipefail`.
- `just lint-core` runs actionlint, zizmor and pinact. zizmor reads waivers only as YAML comments; zizmor and zizmor-action's `version:` move together (F-0178).
- Tool versions written as plain strings (`lint.yml`, `setup-infra-tools`, `load-test.yml`) aren't Dependabot's: the [tool-updates skill](../.claude/skills/tool-updates/SKILL.md) and `scripts/tool-updates.py` own them. Every new release waits 7 days.
- The `app` workflow skips its jobs on a PR that changes nothing the app depends on (`scripts/app-changed.sh`); pushes to the default branch always build, and deploy (a push to `main` or `stable` that isn't the default branch runs nothing: upstream's `stable`, which `just release` moves). The workflows ask the API for the default branch, since a `workflow_dispatch` or scheduled event doesn't carry it (T-0183). `infra-apply` compares with the last applied commit.
- CodeQL runs from `workflows/codeql.yml` (advanced setup; `scripts/github-settings.sh` keeps GitHub's default setup off, which would refuse its results). It skips PRs that change only docs and Markdown, and otherwise scans every language: its checks aren't required, so a skipped run doesn't block a merge. Don't make them required or add a code scanning rule to the ruleset without revisiting that.
- Repo settings and rulesets are applied by the maintainer (`just github-settings`); the required checks are in `rulesets/main.json`.
- More: [engineering notes](../docs/engineering-notes.md#github-ci-and-dependencies).
